local limit = tonumber(ARGV[1])
            local timestamp = tonumber(ARGV[2])
            local window = tonumber(ARGV[3])

            -- remove all requests outside current window
            redis.call("zremrangebyscore", ARGV[4], '-inf', timestamp - window)

            local count = redis.call("zcard", ARGV[4])
            local allowed = count < limit

            if allowed
            then
                redis.call("zadd", ARGV[4], timestamp, ARGV[5])
            end

            local expireAtMilliseconds = math.floor((timestamp + window) * 1000 + 1);
            redis.call("pexpireat", ARGV[4], expireAtMilliseconds)

            if allowed
            then
                redis.call("hincrby", ARGV[6], 'total_successful', 1)
            else
                redis.call("hincrby", ARGV[6], 'total_failed', 1)
            end

            redis.call("pexpireat", ARGV[6], expireAtMilliseconds)

            return { allowed, count }