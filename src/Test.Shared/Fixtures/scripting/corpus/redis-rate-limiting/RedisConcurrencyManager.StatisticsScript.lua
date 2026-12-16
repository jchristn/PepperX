local count = redis.call("zcard", ARGV[1])
            local queue_count = redis.call("zcard", ARGV[2])
            local total_successful_count = redis.call("hget", ARGV[3], 'total_successful')
            local total_failed_count = redis.call("hget", ARGV[3], 'total_failed')

            return { count, queue_count, total_successful_count, total_failed_count }