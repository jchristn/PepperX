
            -- Prepare the input and force the correct data types.
            local limit = tonumber(ARGV[1])
            local rate = tonumber(ARGV[2])
            local period = tonumber(ARGV[3])
            local requested = tonumber(ARGV[4])
            local now = tonumber(ARGV[5])

            -- Load the current state from Redis. We use MGET to save a round-trip.
            local state = redis.call('MGET', ARGV[6], ARGV[7])
            local current_tokens = tonumber(state[1]) or limit
            local last_refreshed = tonumber(state[2]) or 0

            -- Calculate the time and replenishment periods elapsed since the last call.
            local time_since_last_refreshed = math.max(0, now - last_refreshed)
            local periods_since_last_refreshed = math.floor(time_since_last_refreshed / period)

            -- Now we have all the info we need to calculate the current tokens based on the elapsed time.
            current_tokens = math.min(limit, current_tokens + (periods_since_last_refreshed * rate))

            -- We are also able to calculate the time of the last replenishment, which we store and use
            -- to calculate the time after which a client may retry if they are rate limited.
            local time_of_last_replenishment = now
            if last_refreshed > 0 then
                time_of_last_replenishment = last_refreshed + (periods_since_last_refreshed * period)
            end

            -- If the bucket contains enough tokens for the current request, we remove the tokens.
            local allowed = current_tokens >= requested
            if allowed then
                current_tokens = current_tokens - requested
            end

            -- In order to remove rate limit keys automatically from the database, we calculate a TTL
            -- based on the worst-case scenario for the bucket to fill up again.
            -- The worst case is when the bucket is empty and the last replenisment adds less tokens than available.
            local periods_until_full = math.ceil(limit / rate)
            local ttl = math.ceil(periods_until_full * period)

            -- We only store the new state in the database if the request was granted.
            -- This avoids rounding issues and edge cases which can occur if many requests are rate limited.
            if allowed then
                redis.call('SET', ARGV[6], current_tokens, 'PX', ttl)
                redis.call('SET', ARGV[7], time_of_last_replenishment, 'PX', ttl)
            end

            -- Before we return, we can now also calculate when the client may retry again if they are rate limited.
            local retry_after = 0
            if not allowed then
                retry_after = period - (now - time_of_last_replenishment)
            end

            return { allowed, current_tokens, retry_after }