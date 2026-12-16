
if redis.call('EXISTS', KEYS[1]) == 0 then
    return {ARGV[2] + ARGV[3], tonumber(ARGV[4])}
end

if ARGV[1] >= redis.call('HGET', KEYS[1], 'start') and ARGV[1] <= redis.call('HGET', KEYS[1], 'end') then
    return {
        redis.call('HGET', KEYS[1], 'end'),
        ARGV[4] - redis.call('HGET', KEYS[1], 'count')
    }
end

return {ARGV[2] + ARGV[3], tonumber(ARGV[4])}