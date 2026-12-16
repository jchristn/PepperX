local limit = tonumber(ARGV[1])
            local queue_limit = tonumber(ARGV[2])
            local try_enqueue = tonumber(ARGV[3])
            local timestamp = tonumber(ARGV[4])
            -- max seconds it takes to complete a request
            local ttl = 60

            redis.call("zremrangebyscore", ARGV[5], '-inf', timestamp - ttl)

            if queue_limit > 0
            then
                redis.call("zremrangebyscore", ARGV[6], '-inf', timestamp - ttl)
            end

            local count = redis.call("zcard", ARGV[5])
            local allowed = count < limit
            local queued = false
            local queue_count = 0

            if allowed
            then

                if queue_limit > 0
                then
                    queue_count = redis.call("zcard", ARGV[6])
                end

                
                if queue_count == 0 or try_enqueue == 0
                then

                    redis.call("zadd", ARGV[5], timestamp, ARGV[7])

                    if queue_limit > 0
                    then
                        -- remove from pending queue
                        redis.call("zrem", ARGV[6], ARGV[7])
                    end
                
                else
                    -- queue the current request next in line if we have any requests in the pending queue
                    allowed = false

                    queued = queue_count + count < limit + queue_limit

                    if queued
                    then
                        redis.call("zadd", ARGV[6], timestamp, ARGV[7])
                    end

                end
            
            else
                -- try to queue request
                if queue_limit > 0 and try_enqueue == 1
                then

                    queue_count = redis.call("zcard", ARGV[6])
                    queued = queue_count < queue_limit

                    if queued
                    then
                        redis.call("zadd", ARGV[6], timestamp, ARGV[7])
                    end

                end
            end

            if allowed
            then
                redis.call("hincrby", ARGV[8], 'total_successful', 1)
            else
                if queued == false and try_enqueue == 1
                then
                    redis.call("hincrby", ARGV[8], 'total_failed', 1)
                end
            end

            return { allowed, count, queued, queue_count }