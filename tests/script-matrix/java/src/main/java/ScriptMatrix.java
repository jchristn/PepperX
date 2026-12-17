import java.time.Duration;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.List;
import java.util.Objects;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;
import org.redisson.Redisson;
import org.redisson.api.*;
import org.redisson.client.codec.Codec;
import org.redisson.client.codec.IntegerCodec;
import org.redisson.client.codec.StringCodec;
import org.redisson.codec.CompositeCodec;
import org.redisson.config.Config;

/**
 * Redisson against PepperX: every object is used from two clients, on two nodes with --peer.
 *
 * Arguments: --host H --port P --peer H:P --db N; credentials in PEPPERX_RESP_USER and PEPPERX_RESP_PASSWORD.
 */
public final class ScriptMatrix {
    private interface Check {
        void run() throws Exception;
    }

    private static final String PREFIX = "rs" + UUID.randomUUID().toString().substring(0, 8) + ":";
    private static RedissonClient a;
    private static RedissonClient b;
    private static int passed;
    private static int failed;

    public static void main(String[] args) {
        String address = option(args, "--host", "127.0.0.1") + ":" + option(args, "--port", "6379");
        int db = Integer.parseInt(option(args, "--db", "0"));
        a = connect(address, db);
        b = connect(option(args, "--peer", address), db);
        check("redisson: RScript eval, evalSha, and error", ScriptMatrix::scripts);
        check("redisson: RLock, reentrant, refused, watchdog, and wake-up", ScriptMatrix::lock);
        check("redisson: a counter under RLock from two clients", ScriptMatrix::contention);
        check("redisson: fair lock", ScriptMatrix::fairLock);
        check("redisson: fenced lock and spin lock", ScriptMatrix::otherLocks);
        check("redisson: read-write lock", ScriptMatrix::readWriteLock);
        check("redisson: semaphore and expirable semaphore", ScriptMatrix::semaphores);
        check("redisson: count-down latch", ScriptMatrix::latch);
        check("redisson: rate limiter", ScriptMatrix::rateLimiter);
        check("redisson: map cache with expiry", ScriptMatrix::mapCache);
        check("redisson: atomic long, map, and bucket compare-and-set", ScriptMatrix::atomics);
        check("redisson: bounded blocking queue, delayed queue, and priority queue", ScriptMatrix::queues);
        check("redisson: bloom filter, multimap, and set cache", ScriptMatrix::collections);
        check("redisson: transaction", ScriptMatrix::transaction);
        a.getKeys().deleteByPattern("*" + PREFIX + "*");
        a.shutdown();
        b.shutdown();
        System.out.println(passed + " passed, " + failed + " failed");
        System.exit(failed == 0 ? 0 : 1);
    }

    private static String option(String[] args, String name, String fallback) {
        int at = Arrays.asList(args).indexOf(name);
        return at < 0 ? fallback : args[at + 1];
    }

    private static RedissonClient connect(String address, int db) {
        Config config = new Config();
        config.setLockWatchdogTimeout(3000);
        String user = System.getenv("PEPPERX_RESP_USER");
        String password = System.getenv("PEPPERX_RESP_PASSWORD");
        if (user != null && !user.isEmpty()) config.setUsername(user);
        if (password != null && !password.isEmpty()) config.setPassword(password);
        config.useSingleServer().setAddress("redis://" + address).setDatabase(db).setTimeout(20000)
            .setConnectionMinimumIdleSize(4).setConnectionPoolSize(32);
        return Redisson.create(config);
    }

    private static void check(String name, Check check) {
        ExecutorService runner = Executors.newSingleThreadExecutor();
        try {
            runner.submit(() -> {
                check.run();
                return null;
            }).get(90, TimeUnit.SECONDS);
            passed++;
            System.out.println("  PASS  " + name);
        } catch (Exception e) {
            failed++;
            System.out.println("  FAIL  " + name + ": " + (e.getCause() == null ? e : e.getCause()));
            Throwable cause = e.getCause() == null ? e : e.getCause();
            Arrays.stream(cause.getStackTrace()).filter(f -> f.getClassName().startsWith("ScriptMatrix")).forEach(f -> System.out.println("          at " + f));
        } finally {
            runner.shutdownNow();
        }
    }

    private static void same(Object expected, Object actual, String what) {
        if (!Objects.equals(expected, actual)) throw new AssertionError(what + ": expected " + expected + ", got " + actual);
    }

    private static <T> T elsewhere(java.util.concurrent.Callable<T> work) throws Exception {
        // Redisson locks belong to a thread of a client.
        ExecutorService other = Executors.newSingleThreadExecutor();
        try {
            return other.submit(work).get(60, TimeUnit.SECONDS);
        } finally {
            other.shutdown();
        }
    }

    private static void scripts() {
        RScript script = a.getScript(StringCodec.INSTANCE);
        List<Object> keys = Collections.singletonList(PREFIX + "script");
        same("v1", script.eval(RScript.Mode.READ_WRITE, "redis.call('set', KEYS[1], ARGV[1]) return redis.call('get', KEYS[1])", RScript.ReturnType.VALUE, keys, "v1"), "eval");
        String sha = script.scriptLoad("return {KEYS[1], ARGV[1], redis.call('get', KEYS[1])}");
        RScript other = b.getScript(StringCodec.INSTANCE);
        same(List.of(PREFIX + "script", "x", "v1"), other.evalSha(RScript.Mode.READ_ONLY, sha, RScript.ReturnType.LIST, keys, "x"), "evalSha on the other client");
        same(List.of(true, false), other.scriptExists(sha, "0".repeat(40)), "scriptExists");
        try {
            script.eval(RScript.Mode.READ_WRITE, "return redis.error_reply('MINE no')", RScript.ReturnType.VALUE);
        } catch (RuntimeException e) {
            same(true, e.getMessage().contains("MINE no"), "the error text: " + e.getMessage());
            return;
        }
        throw new AssertionError("an error reply raises an exception");
    }

    private static void lock() throws Exception {
        RLock mine = a.getLock(PREFIX + "lock");
        RLock theirs = b.getLock(PREFIX + "lock");
        mine.lock();
        mine.lock();
        same(2, mine.getHoldCount(), "reentrant");
        same(false, theirs.tryLock(), "a held lock is refused");
        Thread.sleep(5000);
        same(true, theirs.isLocked(), "the watchdog extends it");
        CountDownLatch waiting = new CountDownLatch(1);
        ExecutorService other = Executors.newSingleThreadExecutor();
        Future<Long> waiter = other.submit(() -> {
            waiting.countDown();
            if (!theirs.tryLock(30, 20, TimeUnit.SECONDS)) throw new AssertionError("not acquired");
            long at = System.nanoTime();
            theirs.unlock();
            return at;
        });
        waiting.await();
        Thread.sleep(500);
        mine.unlock();
        same(true, theirs.isLocked(), "one unlock of two");
        long released = System.nanoTime();
        mine.unlock();
        long woke = (waiter.get(40, TimeUnit.SECONDS) - released) / 1_000_000;
        other.shutdown();
        same(true, woke < 2000, "the waiter wakes by the message, not by the time-out: " + woke + " ms");
        same(false, mine.isLocked(), "free");
    }

    private static void contention() throws Exception {
        ExecutorService pool = Executors.newFixedThreadPool(8);
        List<Future<?>> work = new ArrayList<>();
        RBucket<Integer> counter = a.getBucket(PREFIX + "count");
        counter.set(0);
        for (int i = 0; i < 8; i++) {
            RedissonClient client = i % 2 == 0 ? a : b;
            work.add(pool.submit(() -> {
                for (int n = 0; n < 10; n++) {
                    RLock lock = client.getLock(PREFIX + "guard");
                    lock.lock(30, TimeUnit.SECONDS);
                    try {
                        RBucket<Integer> bucket = client.getBucket(PREFIX + "count");
                        bucket.set(bucket.get() + 1);
                    } finally {
                        lock.unlock();
                    }
                }
            }));
        }
        for (Future<?> f : work) f.get(80, TimeUnit.SECONDS);
        pool.shutdown();
        same(80, counter.get(), "the counter");
    }

    private static void fairLock() throws Exception {
        RLock first = a.getFairLock(PREFIX + "fair");
        first.lock(60, TimeUnit.SECONDS);
        List<Integer> order = Collections.synchronizedList(new ArrayList<>());
        ExecutorService pool = Executors.newFixedThreadPool(4);
        List<Future<?>> work = new ArrayList<>();
        for (int i = 0; i < 4; i++) {
            int n = i;
            RedissonClient client = i % 2 == 0 ? b : a;
            work.add(pool.submit(() -> {
                RLock lock = client.getFairLock(PREFIX + "fair");
                lock.lock(20, TimeUnit.SECONDS);
                order.add(n);
                lock.unlock();
            }));
            Thread.sleep(400);
        }
        first.unlock();
        for (Future<?> f : work) f.get(60, TimeUnit.SECONDS);
        pool.shutdown();
        same(List.of(0, 1, 2, 3), order, "in the order of the requests");
    }

    private static void otherLocks() throws Exception {
        RFencedLock fenced = a.getFencedLock(PREFIX + "fenced");
        long one = fenced.lockAndGetToken();
        fenced.unlock();
        long two = elsewhere(() -> {
            RFencedLock other = b.getFencedLock(PREFIX + "fenced");
            long token = other.lockAndGetToken();
            other.unlock();
            return token;
        });
        same(one + 1, two, "the next token");
        RLock spin = a.getSpinLock(PREFIX + "spin");
        spin.lock(20, TimeUnit.SECONDS);
        same(false, b.getSpinLock(PREFIX + "spin").tryLock(), "a held spin lock is refused");
        spin.unlock();
    }

    private static void readWriteLock() throws Exception {
        RReadWriteLock mine = a.getReadWriteLock(PREFIX + "rw");
        RReadWriteLock theirs = b.getReadWriteLock(PREFIX + "rw");
        mine.readLock().lock(30, TimeUnit.SECONDS);
        same(true, elsewhere(() -> {
            boolean got = theirs.readLock().tryLock();
            if (got) theirs.readLock().unlock();
            return got;
        }), "two readers");
        same(false, theirs.writeLock().tryLock(), "no writer beside a reader");
        mine.readLock().unlock();
        theirs.writeLock().lock(30, TimeUnit.SECONDS);
        same(false, mine.readLock().tryLock(), "no reader beside a writer");
        same(true, theirs.readLock().tryLock(), "the writer may read");
        theirs.readLock().unlock();
        theirs.writeLock().unlock();
    }

    private static void semaphores() throws Exception {
        RSemaphore semaphore = a.getSemaphore(PREFIX + "sem");
        same(true, semaphore.trySetPermits(2), "permits");
        semaphore.acquire(2);
        RSemaphore other = b.getSemaphore(PREFIX + "sem");
        same(false, other.tryAcquire(), "none left");
        ExecutorService pool = Executors.newSingleThreadExecutor();
        Future<Boolean> waiter = pool.submit(() -> other.tryAcquire(Duration.ofSeconds(30)));
        Thread.sleep(300);
        semaphore.release();
        same(true, waiter.get(40, TimeUnit.SECONDS), "woken by the release");
        pool.shutdown();

        RPermitExpirableSemaphore expirable = a.getPermitExpirableSemaphore(PREFIX + "psem");
        same(true, expirable.trySetPermits(1), "permits");
        String permit = expirable.acquire(1, TimeUnit.SECONDS);
        same(null, b.getPermitExpirableSemaphore(PREFIX + "psem").tryAcquire(), "none left");
        String next = b.getPermitExpirableSemaphore(PREFIX + "psem").tryAcquire(20, 30, TimeUnit.SECONDS);
        same(true, next != null && !next.equals(permit), "free after the lease");
        b.getPermitExpirableSemaphore(PREFIX + "psem").release(next);
    }

    private static void latch() throws Exception {
        RCountDownLatch latch = a.getCountDownLatch(PREFIX + "latch");
        same(true, latch.trySetCount(2), "the count");
        ExecutorService pool = Executors.newSingleThreadExecutor();
        Future<Boolean> waiter = pool.submit(() -> b.getCountDownLatch(PREFIX + "latch").await(30, TimeUnit.SECONDS));
        Thread.sleep(300);
        latch.countDown();
        latch.countDown();
        same(true, waiter.get(40, TimeUnit.SECONDS), "woken");
        pool.shutdown();
    }

    private static void rateLimiter() throws Exception {
        RRateLimiter limiter = a.getRateLimiter(PREFIX + "rate");
        same(true, limiter.trySetRate(RateType.OVERALL, 5, Duration.ofSeconds(2)), "the rate");
        RRateLimiter other = b.getRateLimiter(PREFIX + "rate");
        int allowed = 0;
        for (int i = 0; i < 10; i++) if ((i % 2 == 0 ? limiter : other).tryAcquire()) allowed++;
        same(5, allowed, "5 of 10");
        long start = System.nanoTime();
        other.acquire();
        same(true, (System.nanoTime() - start) / 1_000_000 >= 500, "waits for the window");
    }

    private static void mapCache() throws Exception {
        RMapCache<String, String> map = a.getMapCache(PREFIX + "mc");
        RMapCache<String, String> other = b.getMapCache(PREFIX + "mc");
        ConcurrentHashMap<String, String> events = new ConcurrentHashMap<>();
        other.addListener((org.redisson.api.map.event.EntryCreatedListener<String, String>) e -> events.put(e.getKey(), e.getValue()));
        map.put("long", "1", 1, TimeUnit.MINUTES);
        map.put("short", "2", 1, TimeUnit.SECONDS);
        same("2", other.get("short"), "before the expiry");
        same("1", other.putIfAbsent("long", "x"), "putIfAbsent");
        same(null, map.putIfAbsent("new", "3", 1, TimeUnit.MINUTES), "putIfAbsent of a new key");
        Thread.sleep(1500);
        same(null, other.get("short"), "after the expiry");
        same(true, other.remainTimeToLive("long") > 30000, "time to live");
        same("1", events.get("long"), "the creation event");
        same("1", map.remove("long"), "remove");
    }

    private static void atomics() throws Exception {
        RAtomicLong number = a.getAtomicLong(PREFIX + "al");
        same(true, number.compareAndSet(0, 5), "compare and set");
        same(false, b.getAtomicLong(PREFIX + "al").compareAndSet(4, 6), "wrong expectation");
        same(5L, b.getAtomicLong(PREFIX + "al").getAndSet(9), "get and set");
        // HINCRBYFLOAT needs values that are numbers for the server, so not the default codec.
        Codec codec = new CompositeCodec(StringCodec.INSTANCE, IntegerCodec.INSTANCE);
        RMap<String, Integer> map = a.getMap(PREFIX + "map", codec);
        ExecutorService pool = Executors.newFixedThreadPool(8);
        List<Future<?>> work = new ArrayList<>();
        for (int i = 0; i < 100; i++) {
            RedissonClient client = i % 2 == 0 ? a : b;
            work.add(pool.submit(() -> client.<String, Integer>getMap(PREFIX + "map", codec).addAndGet("n", 1)));
        }
        for (Future<?> f : work) f.get(60, TimeUnit.SECONDS);
        pool.shutdown();
        same(100, map.get("n"), "100 additions");
        same(true, map.replace("n", 100, 1), "replace");
        RBucket<String> bucket = b.getBucket(PREFIX + "bucket");
        same(true, bucket.compareAndSet(null, "one"), "set if absent");
        same(true, a.<String>getBucket(PREFIX + "bucket").compareAndSet("one", "two"), "compare and set");
        same("two", bucket.getAndDelete(), "get and delete");
    }

    private static void queues() throws Exception {
        RBoundedBlockingQueue<String> bounded = a.getBoundedBlockingQueue(PREFIX + "bq");
        same(true, bounded.trySetCapacity(1), "capacity");
        same(true, bounded.offer("1"), "the first");
        RBoundedBlockingQueue<String> other = b.getBoundedBlockingQueue(PREFIX + "bq");
        same(false, other.offer("2"), "full");
        same("1", other.poll(10, TimeUnit.SECONDS), "taken");
        same(true, bounded.offer("3", 10, TimeUnit.SECONDS), "room again");

        RBlockingQueue<String> target = b.getBlockingQueue(PREFIX + "dq");
        RDelayedQueue<String> delayed = a.getDelayedQueue(a.getBlockingQueue(PREFIX + "dq"));
        long start = System.nanoTime();
        delayed.offer("late", 1500, TimeUnit.MILLISECONDS);
        delayed.offer("soon", 300, TimeUnit.MILLISECONDS);
        same("soon", target.poll(30, TimeUnit.SECONDS), "the sooner one");
        same("late", target.poll(30, TimeUnit.SECONDS), "the later one");
        same(true, (System.nanoTime() - start) / 1_000_000 >= 1400, "delayed");
        delayed.destroy();

        RPriorityQueue<Integer> priority = a.getPriorityQueue(PREFIX + "pq");
        priority.addAll(List.of(3, 1, 2));
        RPriorityQueue<Integer> same = b.getPriorityQueue(PREFIX + "pq");
        same(List.of(1, 2, 3), List.of(same.poll(), same.poll(), same.poll()), "the order");
    }

    private static void collections() {
        RBloomFilter<String> filter = a.getBloomFilter(PREFIX + "bf");
        same(true, filter.tryInit(1000, 0.01), "init");
        for (int i = 0; i < 100; i++) filter.add("k" + i);
        RBloomFilter<String> other = b.getBloomFilter(PREFIX + "bf");
        for (int i = 0; i < 100; i++) same(true, other.contains("k" + i), "k" + i);
        same(false, other.contains("missing"), "a missing key");

        RSetMultimap<String, String> multimap = a.getSetMultimap(PREFIX + "mm");
        multimap.put("k", "1");
        multimap.put("k", "2");
        same(2, b.getSetMultimap(PREFIX + "mm").size(), "multimap size");
        same(2, multimap.removeAll("k").size(), "removed values");

        RSetCache<String> set = a.getSetCache(PREFIX + "sc");
        same(true, set.add("x", 1, TimeUnit.MINUTES), "added");
        same(false, b.<String>getSetCache(PREFIX + "sc").add("x", 1, TimeUnit.MINUTES), "there already");
        RScoredSortedSet<String> scores = b.getScoredSortedSet(PREFIX + "zs");
        scores.add(1, "a");
        same(3.0, scores.addScore("a", 2), "score");
    }

    private static void transaction() {
        RTransaction transaction = a.createTransaction(TransactionOptions.defaults());
        RMap<String, String> map = transaction.getMap(PREFIX + "tmap");
        map.put("k", "v");
        transaction.<String>getBucket(PREFIX + "tbucket").set("b");
        same(null, b.getMap(PREFIX + "tmap").get("k"), "not visible before the commit");
        transaction.commit();
        same("v", b.getMap(PREFIX + "tmap").get("k"), "committed");
        same("b", b.getBucket(PREFIX + "tbucket").get(), "committed");
        RTransaction undone = b.createTransaction(TransactionOptions.defaults());
        undone.<String>getBucket(PREFIX + "tbucket").set("c");
        undone.rollback();
        same("b", a.getBucket(PREFIX + "tbucket").get(), "rolled back");
    }
}
