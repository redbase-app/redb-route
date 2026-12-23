using Quartz;
using Quartz.Impl;
using redb.Route.Core;
using redb.Route.Quartz;

namespace redb.Route.Tests.Quartz;

/// <summary>
/// Tests for QuartzRouteJob — the universal Quartz IJob that bridges to consumers.
/// </summary>
public class QuartzRouteJobTests
{
    [Fact]
    public async Task Execute_NoConsumerRegistered_CleansUpOrphan()
    {
        var job = new QuartzRouteJob();
        var scheduler = await StdSchedulerFactory.GetDefaultScheduler();
        await scheduler.Start();

        try
        {
            var jobDetail = JobBuilder.Create<QuartzRouteJob>()
                .UsingJobData("endpointUri", "orphan://test")
                .UsingJobData("contextId", "orphan-ctx")
                .Build();

            var trigger = TriggerBuilder.Create().StartNow().Build();
            var context = new TestJobExecutionContext(scheduler, jobDetail, trigger);

            // No consumer registered, no context — should not throw, just clean up
            var act = () => job.Execute(context);
            await act.Should().NotThrowAsync();
        }
        finally
        {
            await scheduler.Shutdown();
        }
    }

    [Fact]
    public async Task A_fire_that_arrives_after_a_stop_with_pauseJob_leaves_the_paused_job_in_place()
    {
        // A fire the scheduler handed to a worker just before the stop paused the trigger reaches the job after the
        // consumer has gone. Such a job is not an orphan: the route keeps it paused for its next start.
        var scheduler = await new StdSchedulerFactory(new System.Collections.Specialized.NameValueCollection
        {
            ["quartz.scheduler.instanceName"] = "redb-route-late-fire-" + Guid.NewGuid().ToString("N"),
        }).GetScheduler();
        try
        {
            await using var context = new RouteContext();
            context.AddService(typeof(IScheduler), scheduler);
            context.AddComponent(new QuartzTimerComponent());
            context.AddRoutes(r => r.From("qtimer://late-fire?period=60000&pauseJob=true&deleteJob=false").RouteId("late")
                .Process(_ => { }));
            await context.Start();
            var jobKey = new JobKey("late-fire", "redb");
            var triggerKey = new TriggerKey("late-fire", "redb");
            await context.StopRoute("late");

            var late = new TestJobExecutionContext(scheduler, (await scheduler.GetJobDetail(jobKey))!,
                (await scheduler.GetTrigger(triggerKey))!);
            await new QuartzRouteJob().Execute(late);

            (await scheduler.GetTriggerState(triggerKey)).Should().Be(TriggerState.Paused,
                "the late fire must not remove the trigger the stop paused");
            (await scheduler.CheckExists(jobKey)).Should().BeTrue("nor its job");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    /// <summary>
    /// Minimal IJobExecutionContext implementation for testing QuartzRouteJob.Execute() directly.
    /// </summary>
    private sealed class TestJobExecutionContext : IJobExecutionContext
    {
        public TestJobExecutionContext(IScheduler scheduler, IJobDetail jobDetail, ITrigger trigger)
        {
            Scheduler = scheduler;
            JobDetail = jobDetail;
            Trigger = trigger;
            FireTimeUtc = DateTimeOffset.UtcNow;
            ScheduledFireTimeUtc = DateTimeOffset.UtcNow;
        }

        public IScheduler Scheduler { get; }
        public ITrigger Trigger { get; }
        public ICalendar? Calendar => null;
        public bool Recovering => false;
        public TriggerKey RecoveringTriggerKey => null!;
        public int RefireCount => 0;
        public JobDataMap MergedJobDataMap => JobDetail.JobDataMap;
        public IJobDetail JobDetail { get; }
        public IJob JobInstance => null!;
        public DateTimeOffset FireTimeUtc { get; }
        public DateTimeOffset? ScheduledFireTimeUtc { get; }
        public DateTimeOffset? PreviousFireTimeUtc => null;
        public DateTimeOffset? NextFireTimeUtc => null;
        public string FireInstanceId => "test-fire-id";
        public object? Result { get; set; }
        public TimeSpan JobRunTime => TimeSpan.Zero;
        public CancellationToken CancellationToken => CancellationToken.None;

        public void Put(object key, object objectValue) { }
        public object? Get(object key) => null;
    }
}
