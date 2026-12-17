/**
 * Client snippets for the Clients view (M16-10): hashes, streams, transactions, pub/sub, and Lua scripts over RESP in
 * redis-cli, Python, Node.js, and C#, plus the REST command and transaction endpoints and a script with curl.
 *
 * Pure so the exact text is testable; the view fills in the node's host, ports, and a container.
 */

/** The languages the view offers, in tab order. */
export const SNIPPET_LANGUAGES = ['redisCli', 'python', 'node', 'csharp', 'curl'];

/** The topics each language covers, in order. */
export const SNIPPET_TOPICS = ['hashes', 'streams', 'transactions', 'pubsub', 'scripts'];

/** The topics of the curl tab. A script over REST needs `Resp.Scripting.AllowOnCommandInterface`. */
export const CURL_TOPICS = ['command', 'transaction', 'script'];

function shellQuote(text) {
  return `'${String(text).replace(/'/g, "'\\''")}'`;
}

/**
 * Build every snippet. `host` is the node's host name, `restUrl` the REST base URL the console is
 * connected to, `respPort` the RESP listener's port, and `container` the container the curl examples
 * address. Returns `{ [language]: { [topic]: text } }`; curl has the topics in `CURL_TOPICS`.
 */
export function clientSnippets({ host = '127.0.0.1', restUrl = 'http://127.0.0.1:8000', respPort = 6379, container = 'demo' } = {}) {
  const redisUrl = `redis://${host}:${respPort}`;
  const base = String(restUrl).replace(/\/+$/, '');
  const encoded = encodeURIComponent(container);

  return {
    redisCli: {
      hashes: [
        `redis-cli -h ${host} -p ${respPort}`,
        'HSET user:1 name Ada lang en',
        'HEXPIRE user:1 3600 FIELDS 1 lang',
        'HGETALL user:1',
      ].join('\n'),
      streams: [
        'XADD events * type login user 1',
        'XGROUP CREATE events workers 0',
        'XREADGROUP GROUP workers w1 COUNT 10 STREAMS events >',
        'XACK events workers <id>',
      ].join('\n'),
      transactions: ['WATCH balance', 'MULTI', 'DECRBY balance 10', 'INCRBY spent 10', 'EXEC'].join('\n'),
      pubsub: ['# terminal 1', 'SUBSCRIBE news', '# terminal 2', 'PUBLISH news "hello"'].join('\n'),
      scripts: [
        `EVAL "return redis.call('INCRBY', KEYS[1], ARGV[1])" 1 visits 5`,
        `SCRIPT LOAD "return redis.call('GET', KEYS[1])"`,
        'EVALSHA <sha1> 1 visits',
      ].join('\n'),
    },
    python: {
      hashes: [
        'import redis',
        `r = redis.Redis.from_url("${redisUrl}", decode_responses=True)`,
        'r.hset("user:1", mapping={"name": "Ada", "lang": "en"})',
        'print(r.hgetall("user:1"))',
      ].join('\n'),
      streams: [
        'r.xadd("events", {"type": "login", "user": "1"})',
        'r.xgroup_create("events", "workers", id="0", mkstream=True)',
        'for stream, entries in r.xreadgroup("workers", "w1", {"events": ">"}, count=10):',
        '    for entry_id, fields in entries:',
        '        r.xack("events", "workers", entry_id)',
      ].join('\n'),
      transactions: [
        'with r.pipeline() as pipe:',
        '    pipe.watch("balance")',
        '    pipe.multi()',
        '    pipe.decrby("balance", 10)',
        '    pipe.incrby("spent", 10)',
        '    pipe.execute()',
      ].join('\n'),
      pubsub: [
        'p = r.pubsub()',
        'p.subscribe("news")',
        'r.publish("news", "hello")',
        'print(p.get_message(timeout=1.0))',
      ].join('\n'),
      scripts: [
        'add = r.register_script("return redis.call(\'INCRBY\', KEYS[1], ARGV[1])")',
        'print(add(keys=["visits"], args=[5]))',
      ].join('\n'),
    },
    node: {
      hashes: [
        "import Redis from 'ioredis';",
        `const redis = new Redis('${redisUrl}');`,
        "await redis.hset('user:1', { name: 'Ada', lang: 'en' });",
        "console.log(await redis.hgetall('user:1'));",
      ].join('\n'),
      streams: [
        "await redis.xadd('events', '*', 'type', 'login', 'user', '1');",
        "await redis.xgroup('CREATE', 'events', 'workers', '0', 'MKSTREAM');",
        "const batch = await redis.xreadgroup('GROUP', 'workers', 'w1', 'COUNT', 10, 'STREAMS', 'events', '>');",
      ].join('\n'),
      transactions: [
        "await redis.watch('balance');",
        "const results = await redis.multi().decrby('balance', 10).incrby('spent', 10).exec();",
      ].join('\n'),
      pubsub: [
        'const subscriber = redis.duplicate();',
        "await subscriber.subscribe('news');",
        "subscriber.on('message', (channel, message) => console.log(channel, message));",
        "await redis.publish('news', 'hello');",
      ].join('\n'),
      scripts: [
        "redis.defineCommand('add', {",
        '  numberOfKeys: 1,',
        '  lua: "return redis.call(\'INCRBY\', KEYS[1], ARGV[1])",',
        '});',
        "console.log(await redis.add('visits', 5));",
      ].join('\n'),
    },
    csharp: {
      hashes: [
        'using StackExchange.Redis;',
        `var redis = await ConnectionMultiplexer.ConnectAsync("${host}:${respPort}");`,
        'var db = redis.GetDatabase();',
        'await db.HashSetAsync("user:1", new HashEntry[] { new("name", "Ada"), new("lang", "en") });',
        'var fields = await db.HashGetAllAsync("user:1");',
      ].join('\n'),
      streams: [
        'await db.StreamAddAsync("events", new NameValueEntry[] { new("type", "login"), new("user", "1") });',
        'await db.StreamCreateConsumerGroupAsync("events", "workers", "0");',
        'var entries = await db.StreamReadGroupAsync("events", "workers", "w1", ">", count: 10);',
      ].join('\n'),
      transactions: [
        'var tran = db.CreateTransaction();',
        'tran.AddCondition(Condition.KeyExists("balance"));',
        '_ = tran.StringDecrementAsync("balance", 10);',
        '_ = tran.StringIncrementAsync("spent", 10);',
        'bool committed = await tran.ExecuteAsync();',
      ].join('\n'),
      pubsub: [
        'var subscriber = redis.GetSubscriber();',
        'await subscriber.SubscribeAsync(RedisChannel.Literal("news"), (channel, message) => Console.WriteLine(message));',
        'await subscriber.PublishAsync(RedisChannel.Literal("news"), "hello");',
      ].join('\n'),
      scripts: [
        'RedisResult total = await db.ScriptEvaluateAsync(',
        '    "return redis.call(\'INCRBY\', KEYS[1], ARGV[1])",',
        '    new RedisKey[] { "visits" }, new RedisValue[] { 5 });',
      ].join('\n'),
    },
    curl: {
      command: [
        `curl -X POST ${shellQuote(`${base}/v1.0/containers/${encoded}/command?key=user:1`)} \\`,
        "  -H 'Content-Type: application/json' \\",
        `  -d ${shellQuote(JSON.stringify({ Command: 'HSET', Arguments: ['name', 'Ada', 'lang', 'en'] }))}`,
        '',
        `curl -X POST ${shellQuote(`${base}/v1.0/containers/${encoded}/command?key=user:1`)} \\`,
        "  -H 'Content-Type: application/json' \\",
        `  -d ${shellQuote(JSON.stringify({ Command: 'HGETALL' }))}`,
      ].join('\n'),
      transaction: [
        `curl -X POST ${shellQuote(`${base}/v1.0/containers/${encoded}/transaction`)} \\`,
        "  -H 'Content-Type: application/json' \\",
        `  -d ${shellQuote(
          JSON.stringify({
            Watch: [{ Key: 'balance', Version: 0 }],
            Commands: [
              { Key: 'balance', Command: 'INCRBY', Arguments: [100] },
              { Key: 'spent', Command: 'SET', Arguments: ['0'] },
            ],
          }),
        )}`,
      ].join('\n'),
      script: [
        '# Needs Resp.Scripting.AllowOnCommandInterface',
        `curl -X POST ${shellQuote(`${base}/v1.0/containers/${encoded}/command`)} \\`,
        "  -H 'Content-Type: application/json' \\",
        `  -d ${shellQuote(JSON.stringify({ Command: 'EVAL', Arguments: ['return redis.call("INCRBY", KEYS[1], ARGV[1])', 1, 'visits', 5] }))}`,
      ].join('\n'),
    },
  };
}
