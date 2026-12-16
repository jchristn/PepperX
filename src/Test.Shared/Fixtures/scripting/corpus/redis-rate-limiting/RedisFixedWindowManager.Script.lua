local expires_at = tonumber(redis.call("get", ARGV[1]))
            local limit = tonumber(ARGV[2])
            local inc = tonumber(ARGV[3])

            if not expires_at or expires_at < tonumber(ARGV[4]) then
                -- this is either a brand new window,
                -- or this window has closed, but redis hasn't cleaned up the key yet
                -- (redis will clean it up in one more second)
                -- initialize a new rate limit window
                redis.call("set", ARGV[5], 0)
                redis.call("set", ARGV[1], ARGV[6])
                -- tell Redis to clean this up _one second after_ the expires_at time (clock differences).
                -- (Redis will only clean up these keys long after the window has passed)
                redis.call("expireat", ARGV[5], ARGV[6] + 1)
                redis.call("expireat", ARGV[1], ARGV[6] + 1)
                -- since the database was updated, return the new value
                expires_at = ARGV[6]
            end

            -- now that the window either already exists or it was freshly initialized
            -- increment the counter(`incrby` returns a number)

            local current = redis.call("get", ARGV[5])

            if not current then
                current = 0
            else
                current = tonumber(current)
            end

            local allowed = current + inc <= limit

            if allowed then
                current = redis.call("incrby", ARGV[5], inc)
            end 

            return { current, expires_at, allowed } 
        