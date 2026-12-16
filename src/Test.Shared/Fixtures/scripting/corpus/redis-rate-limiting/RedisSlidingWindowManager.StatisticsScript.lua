local count = redis.call("zcard", ARGV[1])
            local total_successful_count = redis.call("hget", ARGV[2], 'total_successful')
            local total_failed_count = redis.call("hget", ARGV[2], 'total_failed')

            return { count, total_successful_count, total_failed_count }