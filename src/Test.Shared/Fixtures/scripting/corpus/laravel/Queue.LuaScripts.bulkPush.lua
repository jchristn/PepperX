-- Push the jobs onto the queue in chunks of 100...
for i = 1, #ARGV, 100 do
    redis.call('rpush', KEYS[1], unpack(ARGV, i, math.min(i+99, #ARGV)))
end

-- Push a notification for every job that was pushed...
local notifications = {}
for i = 1, math.min(#ARGV, 100) do
    notifications[i] = 1
end

for i = 1, #ARGV, 100 do
    redis.call('rpush', KEYS[2], unpack(notifications, 1, math.min(100, #ARGV - i + 1)))
end