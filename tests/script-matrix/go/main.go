// asynq against PepperX: the client and the inspector use one address, the workers and the scheduler the other.
//
// Arguments: --host H --port P --peer H:P --db N; credentials in PEPPERX_RESP_USER and PEPPERX_RESP_PASSWORD. asynq has
// no key prefix (every key starts with "asynq:"), so give it a database of its own.
package main

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"os"
	"reflect"
	"sort"
	"strings"
	"sync"
	"time"

	"github.com/hibiken/asynq"
)

type recorder struct {
	mu   sync.Mutex
	seen []string
	at   map[string]time.Time
}

func (r *recorder) add(s string) int {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.seen = append(r.seen, s)
	if r.at == nil {
		r.at = map[string]time.Time{}
	}
	r.at[s] = time.Now()
	n := 0
	for _, x := range r.seen {
		if x == s {
			n++
		}
	}
	return n
}

func (r *recorder) list() []string {
	r.mu.Lock()
	defer r.mu.Unlock()
	return append([]string(nil), r.seen...)
}

func until(what string, condition func() bool) error {
	end := time.Now().Add(30 * time.Second)
	for time.Now().Before(end) {
		if condition() {
			return nil
		}
		time.Sleep(25 * time.Millisecond)
	}
	return errors.New("timed out: " + what)
}

type env struct {
	producer, worker asynq.RedisClientOpt
	client           *asynq.Client
	inspector        *asynq.Inspector
}

func (e *env) serve(config asynq.Config, handler asynq.HandlerFunc, body func() error) error {
	config.LogLevel = asynq.FatalLevel
	config.DelayedTaskCheckInterval = 100 * time.Millisecond
	config.TaskCheckInterval = 50 * time.Millisecond
	config.ShutdownTimeout = time.Second
	server := asynq.NewServer(e.worker, config)
	if err := server.Start(handler); err != nil {
		return err
	}
	defer server.Shutdown()
	return body()
}

func (e *env) enqueue(name string, options ...asynq.Option) (*asynq.TaskInfo, error) {
	return e.client.Enqueue(asynq.NewTask(name, []byte(name)), options...)
}

func (e *env) basic() error {
	r := &recorder{}
	return e.serve(asynq.Config{Concurrency: 10}, func(_ context.Context, t *asynq.Task) error {
		r.add(string(t.Payload()))
		_, err := t.ResultWriter().Write([]byte("did " + string(t.Payload())))
		return err
	}, func() error {
		for i := 0; i < 200; i++ {
			if _, err := e.client.Enqueue(asynq.NewTask("basic", []byte(fmt.Sprint(i))), asynq.Retention(time.Minute)); err != nil {
				return err
			}
		}
		if err := until("200 tasks completed", func() bool {
			info, err := e.inspector.GetQueueInfo("default")
			return err == nil && info.Completed == 200
		}); err != nil {
			return err
		}
		distinct := map[string]bool{}
		for _, s := range r.list() {
			distinct[s] = true
		}
		if len(distinct) != 200 || len(r.list()) != 200 {
			return fmt.Errorf("%d tasks, %d runs", len(distinct), len(r.list()))
		}
		done, err := e.inspector.ListCompletedTasks("default", asynq.PageSize(1))
		if err != nil || len(done) != 1 || !strings.HasPrefix(string(done[0].Result), "did ") {
			return fmt.Errorf("the result: %v %v", done, err)
		}
		n, err := e.inspector.DeleteAllCompletedTasks("default")
		if err != nil || n != 200 {
			return fmt.Errorf("deleted %d: %v", n, err)
		}
		return nil
	})
}

func (e *env) delayedAndUnique() error {
	r := &recorder{}
	start := time.Now()
	if _, err := e.enqueue("late", asynq.ProcessIn(3*time.Second)); err != nil {
		return err
	}
	if _, err := e.enqueue("once", asynq.Unique(time.Minute), asynq.ProcessIn(500*time.Millisecond)); err != nil {
		return err
	}
	if _, err := e.enqueue("once", asynq.Unique(time.Minute)); !errors.Is(err, asynq.ErrDuplicateTask) {
		return fmt.Errorf("expected a duplicate, got %v", err)
	}
	if _, err := e.enqueue("id", asynq.TaskID("fixed"), asynq.Retention(time.Minute)); err != nil {
		return err
	}
	if _, err := e.enqueue("id", asynq.TaskID("fixed")); !errors.Is(err, asynq.ErrTaskIDConflict) {
		return fmt.Errorf("expected an ID conflict, got %v", err)
	}
	return e.serve(asynq.Config{Concurrency: 5}, func(_ context.Context, t *asynq.Task) error {
		r.add(t.Type())
		return nil
	}, func() error {
		if err := until("3 tasks", func() bool { return len(r.list()) == 3 }); err != nil {
			return err
		}
		// asynq stores whole seconds, so the task may run up to a second early.
		if waited := r.at["late"].Sub(start); waited < 1900*time.Millisecond {
			return fmt.Errorf("the delayed task ran after %v", waited)
		}
		// The unique lock goes away when the task is done.
		return until("the unique lock is released", func() bool {
			_, err := e.enqueue("once", asynq.Unique(time.Second))
			return err == nil
		})
	})
}

func (e *env) retryAndArchive() error {
	r := &recorder{}
	config := asynq.Config{Concurrency: 2, RetryDelayFunc: func(int, error, *asynq.Task) time.Duration { return 100 * time.Millisecond }}
	return e.serve(config, func(_ context.Context, t *asynq.Task) error {
		n := r.add(t.Type())
		if t.Type() == "flaky" && n < 3 || t.Type() == "bad" && n < 3 {
			return errors.New("not yet")
		}
		return nil
	}, func() error {
		if _, err := e.enqueue("flaky", asynq.MaxRetry(5), asynq.Retention(time.Minute), asynq.TaskID("flaky")); err != nil {
			return err
		}
		if _, err := e.enqueue("bad", asynq.MaxRetry(1), asynq.TaskID("bad"), asynq.Retention(time.Minute)); err != nil {
			return err
		}
		if err := until("flaky completed", func() bool {
			t, err := e.inspector.GetTaskInfo("default", "flaky")
			return err == nil && t.State == asynq.TaskStateCompleted && t.Retried == 2
		}); err != nil {
			return err
		}
		if err := until("bad archived", func() bool {
			t, err := e.inspector.GetTaskInfo("default", "bad")
			return err == nil && t.State == asynq.TaskStateArchived && t.LastErr == "not yet"
		}); err != nil {
			return err
		}
		if err := e.inspector.RunTask("default", "bad"); err != nil {
			return err
		}
		return until("bad completed after RunTask", func() bool {
			t, err := e.inspector.GetTaskInfo("default", "bad")
			return err == nil && t.State == asynq.TaskStateCompleted
		})
	})
}

func (e *env) priorityAndPause() error {
	r := &recorder{}
	for _, queue := range []string{"low", "default", "critical"} {
		for i := 0; i < 3; i++ {
			if _, err := e.enqueue(queue, asynq.Queue(queue)); err != nil {
				return err
			}
		}
	}
	if err := e.inspector.PauseQueue("low"); err != nil {
		return err
	}
	config := asynq.Config{Concurrency: 1, StrictPriority: true, Queues: map[string]int{"critical": 3, "default": 2, "low": 1}}
	return e.serve(config, func(_ context.Context, t *asynq.Task) error {
		r.add(t.Type())
		return nil
	}, func() error {
		if err := until("6 tasks", func() bool { return len(r.list()) == 6 }); err != nil {
			return err
		}
		time.Sleep(500 * time.Millisecond)
		if len(r.list()) != 6 {
			return errors.New("a paused queue was served")
		}
		if err := e.inspector.UnpauseQueue("low"); err != nil {
			return err
		}
		if err := until("9 tasks", func() bool { return len(r.list()) == 9 }); err != nil {
			return err
		}
		if want := strings.Fields("critical critical critical default default default low low low"); !reflect.DeepEqual(r.list(), want) {
			return fmt.Errorf("order %v", r.list())
		}
		return nil
	})
}

func (e *env) cancelRunning() error {
	started, canceled := make(chan struct{}), make(chan struct{})
	return e.serve(asynq.Config{Concurrency: 1}, func(ctx context.Context, t *asynq.Task) error {
		close(started)
		<-ctx.Done()
		close(canceled)
		return asynq.SkipRetry
	}, func() error {
		time.Sleep(500 * time.Millisecond) // the worker's subscription to the cancel channel
		if _, err := e.enqueue("long", asynq.TaskID("long"), asynq.Timeout(time.Minute)); err != nil {
			return err
		}
		<-started
		if err := e.inspector.CancelProcessing("long"); err != nil {
			return err
		}
		select {
		case <-canceled:
			return nil
		case <-time.After(20 * time.Second):
			return errors.New("the cancel message did not arrive")
		}
	})
}

func (e *env) groups() error {
	r := &recorder{}
	config := asynq.Config{Concurrency: 2, GroupGracePeriod: time.Second, GroupMaxSize: 5, GroupAggregator: asynq.GroupAggregatorFunc(func(group string, tasks []*asynq.Task) *asynq.Task {
		parts := []string{}
		for _, t := range tasks {
			parts = append(parts, string(t.Payload()))
		}
		sort.Strings(parts)
		return asynq.NewTask("aggregated", []byte(group+":"+strings.Join(parts, "")))
	})}
	return e.serve(config, func(_ context.Context, t *asynq.Task) error {
		r.add(string(t.Payload()))
		return nil
	}, func() error {
		for _, s := range strings.Split("abcde", "") {
			if _, err := e.client.Enqueue(asynq.NewTask("part", []byte(s)), asynq.Group("g")); err != nil {
				return err
			}
		}
		if err := until("the aggregated tasks", func() bool { return len(strings.ReplaceAll(strings.Join(r.list(), ""), "g:", "")) == 5 }); err != nil {
			return fmt.Errorf("%w: %v", err, r.list())
		}
		return nil
	})
}

func (e *env) periodic() error {
	r := &recorder{}
	scheduler := asynq.NewScheduler(e.worker, &asynq.SchedulerOpts{LogLevel: asynq.FatalLevel})
	if _, err := scheduler.Register("@every 1s", asynq.NewTask("tick", nil)); err != nil {
		return err
	}
	if err := scheduler.Start(); err != nil {
		return err
	}
	defer scheduler.Shutdown()
	return e.serve(asynq.Config{Concurrency: 1}, func(_ context.Context, t *asynq.Task) error {
		r.add(t.Type())
		return nil
	}, func() error {
		return until("3 ticks", func() bool { return len(r.list()) >= 3 })
	})
}

func (e *env) clean() {
	queues, err := e.inspector.Queues()
	if err != nil {
		return
	}
	for _, queue := range queues {
		_ = e.inspector.DeleteQueue(queue, true)
	}
}

func main() {
	host := flag.String("host", "127.0.0.1", "")
	port := flag.Int("port", 6379, "")
	peer := flag.String("peer", "", "")
	db := flag.Int("db", 0, "")
	flag.Parse()
	address := fmt.Sprintf("%s:%d", *host, *port)
	if *peer == "" {
		*peer = address
	}
	user, password := os.Getenv("PEPPERX_RESP_USER"), os.Getenv("PEPPERX_RESP_PASSWORD")
	e := &env{
		producer: asynq.RedisClientOpt{Addr: address, DB: *db, Username: user, Password: password},
		worker:   asynq.RedisClientOpt{Addr: *peer, DB: *db, Username: user, Password: password},
	}
	e.inspector = asynq.NewInspector(e.producer)
	passed, failed := 0, 0
	for _, c := range []struct {
		name string
		run  func() error
	}{
		{"asynq: 200 tasks, each done once, with results", e.basic},
		{"asynq: delayed, unique, and fixed IDs", e.delayedAndUnique},
		{"asynq: retries, archive, and RunTask", e.retryAndArchive},
		{"asynq: strict priority and a paused queue", e.priorityAndPause},
		{"asynq: cancel a running task", e.cancelRunning},
		{"asynq: groups", e.groups},
		{"asynq: periodic tasks", e.periodic},
	} {
		e.clean()
		e.client = asynq.NewClient(e.producer) // a client registers a queue only once, so not after DeleteQueue
		if err := c.run(); err != nil {
			failed++
			fmt.Printf("  FAIL  %s: %v\n", c.name, err)
		} else {
			passed++
			fmt.Printf("  PASS  %s\n", c.name)
		}
		_ = e.client.Close()
	}
	e.clean()
	fmt.Printf("%d passed, %d failed\n", passed, failed)
	if failed > 0 {
		os.Exit(1)
	}
}
