# Sidekiq against PepperX: the client pushes to one address, the workers and the poller use the other.
#
# Arguments: --host H --port P --peer H:P --db N; credentials in PEPPERX_RESP_USER and PEPPERX_RESP_PASSWORD. Sidekiq has no
# key prefix, so give it a database of its own; it is emptied at the start and at the end (FLUSHDB).

require "optparse"
require "sidekiq"
require "sidekiq/api"
require "sidekiq/embedded"

options = {host: "127.0.0.1", port: 6379, peer: nil, db: 0}
OptionParser.new do |o|
  o.on("--host HOST") { |v| options[:host] = v }
  o.on("--port PORT", Integer) { |v| options[:port] = v }
  o.on("--peer PEER") { |v| options[:peer] = v }
  o.on("--db DB", Integer) { |v| options[:db] = v }
end.parse!

def redis_options(address, db)
  {url: "redis://#{address}/#{db}", username: ENV["PEPPERX_RESP_USER"], password: ENV["PEPPERX_RESP_PASSWORD"], timeout: 10}.compact
end

ADDRESS = "#{options[:host]}:#{options[:port]}"
PEER = options[:peer] || ADDRESS
DB = options[:db]
Sidekiq.default_configuration.logger.level = Logger::FATAL
Sidekiq.configure_client { |config| config.redis = redis_options(ADDRESS, DB) }

SEEN = Queue.new
TRIES = Hash.new(0)

class Plain
  include Sidekiq::Job
  def perform(value) = SEEN << [value, Time.now.to_f]
end

class Flaky
  include Sidekiq::Job
  sidekiq_options retry: 3
  sidekiq_retry_in { 0 }
  def perform
    raise "not yet" if (TRIES[:flaky] += 1) < 2
    SEEN << ["flaky", Time.now.to_f]
  end
end

class Hopeless
  include Sidekiq::Job
  sidekiq_options retry: 0
  def perform = raise("always")
end

def assert(condition, what) = condition || raise(what)

def wait_until(what, seconds = 60)
  stop = Time.now + seconds
  until yield
    raise "timed out: #{what}" if Time.now > stop
    sleep 0.05
  end
end

def seen = Array.new(SEEN.size) { SEEN.pop }

# The embedded server has a configuration of its own, so its connections go to the other node.
def with_workers(queues: ["default"], concurrency: 5)
  config = Sidekiq::Config.new(queues: queues, concurrency: concurrency, poll_interval_average: 0.5, average_scheduled_poll_interval: 1)
  config.logger = Logger.new($stdout, level: Logger::FATAL)
  config.error_handlers.clear
  config.redis = redis_options(PEER, DB)
  config.queues = queues
  config.concurrency = concurrency
  embedded = Sidekiq::Embedded.new(config)
  embedded.run
  yield
ensure
  embedded&.stop
end

CHECKS = {
  "sidekiq: 200 jobs, each done once" => lambda do
    Plain.perform_bulk(Array.new(200) { |i| [i] })
    with_workers(concurrency: 10) { wait_until("200 jobs") { SEEN.size >= 200 && Sidekiq::Stats.new.processed >= 200 } }
    assert(seen.map(&:first).sort == (0...200).to_a, "each once")
  end,
  "sidekiq: scheduled jobs (zpopbyscore script)" => lambda do
    start = Time.now.to_f
    20.times { |i| Plain.perform_in(2, i) }
    Plain.perform_in(3600, "far")
    assert(Sidekiq::ScheduledSet.new.size == 21, "scheduled")
    with_workers { wait_until("20 scheduled jobs") { SEEN.size >= 20 } }
    done = seen
    assert(done.map(&:first).sort == (0...20).to_a, "each once: #{done}")
    assert(done.map(&:last).min - start >= 1.9, "not before the time")
    assert(Sidekiq::ScheduledSet.new.map { |job| job.args.first } == ["far"], "the far one waits")
  end,
  "sidekiq: two pollers take every due job once" => lambda do
    200.times { |i| Plain.perform_in(1, i) }
    with_workers { with_workers { wait_until("200 scheduled jobs") { SEEN.size >= 200 } } }
    assert(seen.map(&:first).sort == (0...200).to_a, "each once")
  end,
  "sidekiq: retry and the dead set" => lambda do
    Flaky.perform_async
    Hopeless.perform_async
    with_workers do
      wait_until("the retry") { SEEN.size == 1 }
      wait_until("the dead set") { Sidekiq::Stats.new.failed >= 2 }
    end
    assert(seen.first.first == "flaky" && TRIES[:flaky] == 2, "retried once")
    assert(Sidekiq::RetrySet.new.size == 0, "nothing left to retry")
  end,
  "sidekiq: strict queue order" => lambda do
    3.times { Plain.set(queue: "low").perform_async("low") }
    3.times { Plain.set(queue: "high").perform_async("high") }
    with_workers(queues: ["high", "low"], concurrency: 1) { wait_until("6 jobs") { SEEN.size >= 6 } }
    assert(seen.map(&:first) == %w[high high high low low low], "order")
  end,
  "redis-client: EVAL, EVALSHA, and NOSCRIPT" => lambda do
    Sidekiq.redis do |conn|
      sha = conn.call("SCRIPT", "LOAD", "return {KEYS[1], ARGV[1], redis.call('incr', KEYS[1])}")
      assert(conn.call("EVALSHA", sha, 1, "n", "x") == ["n", "x", 1], "EVALSHA")
      begin
        conn.call("EVALSHA", "0" * 40, 0)
        raise "expected NOSCRIPT"
      rescue RedisClient::NoScriptError
        conn.call("DEL", "n")
      end
    end
  end
}

failed = 0
CHECKS.each do |name, check|
  Sidekiq.redis { |conn| conn.call("FLUSHDB") }
  SEEN.clear
  check.call
  puts "  PASS  #{name}"
rescue => e
  failed += 1
  puts "  FAIL  #{name}: #{e.class}: #{e.message} #{e.backtrace.first(4)}"
end
Sidekiq.redis { |conn| conn.call("FLUSHDB") }
puts "#{CHECKS.size - failed} passed, #{failed} failed"
exit(failed == 0 ? 0 : 1)
