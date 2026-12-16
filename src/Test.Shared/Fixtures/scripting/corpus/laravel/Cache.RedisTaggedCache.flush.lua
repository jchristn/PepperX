    local prefix = table.remove(ARGV, 1)

    for i, key in ipairs(KEYS) do
        redis.call('DEL', key)

        for j, arg in ipairs(ARGV) do
            local zkey = string.gsub(key, prefix, "")
            redis.call('ZREM', arg, zkey)
        end
    end