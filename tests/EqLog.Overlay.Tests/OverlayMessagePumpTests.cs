using System.Text.RegularExpressions;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using EqLog.Application.Sessions;
using EqLog.Core;
using EqLog.Core.Parsing;
using EqLog.Core.Triggers;
using EqLog.Overlay.Messaging;
using EqLog.Overlay.ViewModels;
using Xunit;

namespace EqLog.Overlay.Tests;

public sealed class OverlayMessagePumpTests
{
    [Fact]
    public void PumpOnce_DispatchesQueuedTickFramesAndCompletionInOrder()
    {
        RunOnDispatcher(async () =>
        {
            var feed = new FakeLogFeed();
            using var pump = new OverlayMessagePump(feed);
            var log = new List<string>();
            var spawns = new FakeFrameReceiver("spawns", log, new FrameRequirements(Spawns: true));
            var hidden = new FakeFrameReceiver("hidden", log, new FrameRequirements(SpellDurations: true)) { WantsFrames = false };
            var chat = new FakeFrameReceiver("chat", log, new FrameRequirements(new HashSet<ChatChannel> { ChatChannel.Guild }));
            pump.Subscribe<OverlayFrameMessage>(spawns);
            pump.Subscribe<OverlayFrameMessage>(hidden);
            pump.Subscribe<OverlayFrameMessage>(chat);
            pump.Subscribe<OverlayTickMessage>(_ => log.Add("tick"));
            pump.Subscribe<MobConsideredMessage>(message => log.Add("consider " + message.Zone));
            pump.Subscribe<OverlayFrameCompletedMessage>(_ => log.Add("completed"));

            feed.RaiseConsider("Nektulos");
            Assert.Empty(log);

            Assert.True(await pump.PumpOnceAsync());

            Assert.Equal(new[] { "consider Nektulos", "tick", "spawns", "chat", "completed" }, log);
            var requirements = Assert.Single(feed.Captures);
            Assert.True(requirements.Spawns);
            Assert.False(requirements.SpellDurations);
            Assert.Equal(new[] { ChatChannel.Guild }, requirements.ChatChannels!);
            Assert.Same(spawns.Frames[0], chat.Frames[0]);
        });
    }

    [Fact]
    public void PumpOnce_DiscardsFrameWhenLogChangesDuringCapture()
    {
        RunOnDispatcher(async () =>
        {
            var feed = new FakeLogFeed();
            using var pump = new OverlayMessagePump(feed);
            var log = new List<string>();
            var receiver = new FakeFrameReceiver("overlay", log, FrameRequirements.None);
            pump.Subscribe<OverlayFrameMessage>(receiver);
            pump.Subscribe<OverlayFrameCompletedMessage>(_ => log.Add("completed"));
            feed.OnCapture = () => feed.Revision++;

            Assert.False(await pump.PumpOnceAsync());
            Assert.Empty(log);

            feed.OnCapture = null;
            Assert.True(await pump.PumpOnceAsync());
            Assert.Equal(new[] { "overlay", "completed" }, log);
        });
    }

    [Fact]
    public void PumpOnce_WhileHistoryLoads_RendersAtMostOncePerReplayInterval()
    {
        RunOnDispatcher(async () =>
        {
            var feed = new FakeLogFeed { Progress = new(5, 10, 1, false) };
            using var pump = new OverlayMessagePump(feed);
            var log = new List<string>();
            pump.Subscribe<OverlayFrameMessage>(new FakeFrameReceiver("overlay", log, FrameRequirements.None));
            pump.Subscribe<OverlayTickMessage>(_ => log.Add("tick"));

            Assert.True(await pump.PumpOnceAsync());
            Assert.False(await pump.PumpOnceAsync());
            Assert.Equal(new[] { "tick", "overlay", "tick" }, log);

            feed.Progress = new(10, 10, 1, true);
            Assert.True(await pump.PumpOnceAsync());
            Assert.Equal(new[] { "tick", "overlay", "tick", "tick", "overlay" }, log);
        });
    }

    [Fact]
    public void ReaderEvents_DeliverBackgroundMessagesNowAndQueueLiveAlerts()
    {
        RunOnDispatcher(async () =>
        {
            var feed = new FakeLogFeed();
            var pump = new OverlayMessagePump(feed);
            var batches = new List<LogBatchMessage>();
            var spells = new List<string>();
            var alerts = new List<TriggerAlertsMessage>();
            pump.SubscribeBackground<LogBatchMessage>(batches.Add);
            var spellSubscription = pump.SubscribeBackground<SpellObservedMessage>(message => spells.Add(message.Spell));
            pump.Subscribe<TriggerAlertsMessage>(alerts.Add);
            feed.Alerts = [Alert("Hello", sound: false)];

            feed.RaiseBatch(live: false);
            Assert.Single(batches);
            Assert.Equal(0, feed.TriggerMatches);

            feed.RaiseBatch(live: true);
            Assert.Equal(2, batches.Count);
            Assert.Equal(1, feed.TriggerMatches);
            Assert.Empty(alerts);
            await pump.PumpOnceAsync();
            Assert.Same(feed.Alerts[0], Assert.Single(Assert.Single(alerts).Alerts));

            feed.RaiseSpell("Spirit of Wolf");
            spellSubscription.Dispose();
            feed.RaiseSpell("Levitate");
            Assert.Equal(new[] { "Spirit of Wolf" }, spells);

            pump.Dispose();
            feed.RaiseBatch(live: true);
            Assert.Equal(2, batches.Count);
            Assert.False(await pump.PumpOnceAsync());
        });
    }

    [Fact]
    public void AlertsOverlay_KeepsNewestAlertsUntilTheyExpire()
    {
        RunOnDispatcher(() =>
        {
            var definition = Assert.Single(OverlayPresenters.All, item => item.Key == "alerts");
            var now = new DateTime(2026, 11, 1, 20, 0, 0);
            int sounds = 0;
            var vm = new AlertsOverlayViewModel(definition, NullOverlayActions.Instance, EmptyOverlayViewSource.Instance,
                () => sounds++, _ =>
                {
                }, () => now);

            vm.Receive(new TriggerAlertsMessage([Alert("Quiet", sound: false, seconds: 2)]));
            Assert.Equal(0, sounds);
            vm.Receive(new TriggerAlertsMessage(Enumerable.Range(1, AlertsOverlayViewModel.MaxAlerts)
                .Select(i => Alert("Loud " + i, sound: i == 1, seconds: 10)).ToArray()));
            Assert.Equal(1, sounds);
            Assert.Equal(AlertsOverlayViewModel.MaxAlerts, vm.ActiveAlerts.Count);
            Assert.Equal("Loud 1", vm.ActiveAlerts[0].Text);

            now = now.AddSeconds(11);
            vm.Receive(new TriggerAlertsMessage([Alert("Later", sound: false)]));
            Assert.Equal("Later", Assert.Single(vm.ActiveAlerts).Text);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void AlertsOverlay_DelayedAlertCountsDownThenShows()
    {
        RunOnDispatcher(() =>
        {
            var definition = Assert.Single(OverlayPresenters.All, item => item.Key == "alerts");
            var now = new DateTime(2026, 11, 1, 20, 0, 0);
            int sounds = 0;
            var vm = new AlertsOverlayViewModel(definition, NullOverlayActions.Instance, EmptyOverlayViewSource.Instance,
                () => sounds++, _ =>
                {
                }, () => now);
            var dirge = Alert("Recast Dirge", sound: true, seconds: 5);
            dirge.Trigger.DelaySeconds = 15;

            vm.Receive(new TriggerAlertsMessage([dirge]));
            Assert.Empty(vm.ActiveAlerts);
            Assert.Equal(0, sounds);
            Assert.Equal("15s", Assert.Single(vm.WaitingAlerts).Countdown);

            // A repeat while waiting is ignored unless the trigger restarts its countdown.
            now = now.AddSeconds(6);
            vm.Receive(new TriggerAlertsMessage([dirge]));
            Assert.Equal("9s", Assert.Single(vm.WaitingAlerts).Countdown);

            dirge.Trigger.RestartDelay = true;
            now = now.AddSeconds(3);
            vm.Receive(new TriggerAlertsMessage([dirge]));
            Assert.Equal("15s", Assert.Single(vm.WaitingAlerts).Countdown);

            now = now.AddSeconds(15);
            vm.Receive(new TriggerAlertsMessage([]));
            Assert.Empty(vm.WaitingAlerts);
            Assert.Equal("Recast Dirge", Assert.Single(vm.ActiveAlerts).Text);
            Assert.Equal(1, sounds);
            Assert.Equal(20, AlertsOverlayViewModel.DisplaySeconds([dirge]));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void AlertsOverlay_CooldownShowsOneAlertForABurstOfLines()
    {
        RunOnDispatcher(() =>
        {
            var definition = Assert.Single(OverlayPresenters.All, item => item.Key == "alerts");
            var now = new DateTime(2026, 11, 1, 20, 0, 0);
            int sounds = 0;
            var vm = new AlertsOverlayViewModel(definition, NullOverlayActions.Instance, EmptyOverlayViewSource.Instance,
                () => sounds++, _ =>
                {
                }, () => now);
            var hit = Alert("Hit", sound: true, seconds: 30);

            vm.Receive(new TriggerAlertsMessage([hit, hit, hit]));
            now = now.AddSeconds(1);
            vm.Receive(new TriggerAlertsMessage([hit]));
            now = now.AddSeconds(0.9);
            vm.Receive(new TriggerAlertsMessage([hit]));
            Assert.Single(vm.ActiveAlerts);
            Assert.Equal(1, sounds);

            now = now.AddSeconds(0.2);
            vm.Receive(new TriggerAlertsMessage([hit]));
            Assert.Equal(2, vm.ActiveAlerts.Count);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void AlertsOverlay_StartStopSurvivesExpiryAndRepeatsThenStopsWithoutCooldown()
    {
        RunOnDispatcher(() =>
        {
            var definition = Assert.Single(OverlayPresenters.All, item => item.Key == "alerts");
            var now = new DateTime(2026, 11, 1);
            int sounds = 0;
            var vm = new AlertsOverlayViewModel(definition, NullOverlayActions.Instance, EmptyOverlayViewSource.Instance,
                () => sounds++, error => Assert.Fail(error), () => now);
            var trigger = AlertTriggerPresets.Stun();
            trigger.Seconds = double.PositiveInfinity;
            trigger.CooldownSeconds = 60;
            var matcher = new TriggerMatcher([trigger], "Que");
            Assert.Equal(8, AlertsOverlayViewModel.DisplaySeconds(matcher.Match(["You are stunned!"])));

            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are no longer stunned."])));
            Assert.Empty(vm.ActiveAlerts);
            Assert.Equal(0, sounds);

            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are stunned!", "You are stunned!"])));
            now = now.AddMinutes(2);
            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are stunned!"])));
            Assert.Equal("STUNNED!", Assert.Single(vm.ActiveAlerts).Text);
            Assert.Equal(1, sounds);

            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are no longer stunned.", "You are stunned!"])));
            Assert.Single(vm.ActiveAlerts);
            Assert.Equal(2, sounds);
            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are no longer stunned."])));
            Assert.Empty(vm.ActiveAlerts);
            Assert.Equal(2, sounds);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AlertsOverlay_EndCancelsDelayedStartOrStopsReleasedAlert(bool releaseFirst, bool overdue)
    {
        RunOnDispatcher(() =>
        {
            var definition = Assert.Single(OverlayPresenters.All, item => item.Key == "alerts");
            var now = new DateTime(2026, 11, 1);
            int sounds = 0;
            var vm = new AlertsOverlayViewModel(definition, NullOverlayActions.Instance, EmptyOverlayViewSource.Instance,
                () => sounds++, error => Assert.Fail(error), () => now);
            var trigger = AlertTriggerPresets.Stun();
            trigger.DelaySeconds = 5;
            trigger.Seconds = 1;
            trigger.RestartDelay = true;
            var matcher = new TriggerMatcher([trigger], "Que");

            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are stunned!"])));
            now = now.AddSeconds(2);
            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are stunned!"])));
            Assert.Equal("3s", Assert.Single(vm.WaitingAlerts).Countdown);

            if (overdue)
            {
                now = now.AddSeconds(20);
            }

            if (releaseFirst)
            {
                vm.Receive(new TriggerAlertsMessage([]));
                Assert.Single(vm.ActiveAlerts);
                Assert.Equal(1, sounds);
            }

            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are no longer stunned."])));
            now = now.AddSeconds(30);
            vm.Receive(new TriggerAlertsMessage([]));
            Assert.Empty(vm.ActiveAlerts);
            Assert.Empty(vm.WaitingAlerts);
            Assert.Equal(releaseFirst ? 1 : 0, sounds);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void AlertsOverlay_EndStopsOnlyItsRuleAndNewTimedAlertsDoNotEvictIt()
    {
        RunOnDispatcher(() =>
        {
            var definition = Assert.Single(OverlayPresenters.All, item => item.Key == "alerts");
            var now = new DateTime(2026, 11, 1);
            var vm = new AlertsOverlayViewModel(definition, NullOverlayActions.Instance, EmptyOverlayViewSource.Instance,
                () =>
                {
                }, error => Assert.Fail(error), () => now);
            var matcher = new TriggerMatcher(
            [
                AlertTriggerPresets.Stun(),
                new AlertTrigger { Name = "Root", Simple = "rooted", EndSimple = "free", Text = "ROOTED" },
            ], "Que");

            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are stunned!", "rooted"])));
            vm.Receive(new TriggerAlertsMessage(Enumerable.Range(1, AlertsOverlayViewModel.MaxAlerts)
                .Select(index => Alert("Timed " + index, sound: false)).ToArray()));
            Assert.Contains(vm.ActiveAlerts, alert => alert.Text == "STUNNED!");
            Assert.Contains(vm.ActiveAlerts, alert => alert.Text == "ROOTED");

            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are no longer stunned."])));
            Assert.DoesNotContain(vm.ActiveAlerts, alert => alert.Text == "STUNNED!");
            Assert.Contains(vm.ActiveAlerts, alert => alert.Text == "ROOTED");
            Assert.Contains(vm.ActiveAlerts, alert => alert.Text.StartsWith("Timed ", StringComparison.Ordinal));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void AlertsOverlay_RemovedOrDisabledRulesAndLogChangesClearStartStopStateOnly()
    {
        RunOnDispatcher(() =>
        {
            var definition = Assert.Single(OverlayPresenters.All, item => item.Key == "alerts");
            var now = new DateTime(2026, 11, 1);
            var vm = new AlertsOverlayViewModel(definition, NullOverlayActions.Instance, EmptyOverlayViewSource.Instance,
                () =>
                {
                }, error => Assert.Fail(error), () => now);
            var stun = AlertTriggerPresets.Stun();
            var root = new AlertTrigger { Name = "Root", Simple = "rooted", EndSimple = "free", DelaySeconds = 10 };
            var matcher = new TriggerMatcher([stun, root], "Que");
            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are stunned!", "rooted"])));
            vm.Receive(new TriggerAlertsMessage([Alert("Timed", sound: false)]));
            vm.RetainStartStopAlerts([stun, root]);
            Assert.Equal(2, vm.ActiveAlerts.Count);
            Assert.Single(vm.WaitingAlerts);

            stun.Enabled = false;
            vm.RetainStartStopAlerts([stun, root]);
            Assert.Equal("Timed", Assert.Single(vm.ActiveAlerts).Text);
            Assert.Single(vm.WaitingAlerts);

            vm.RetainStartStopAlerts([]);
            Assert.Empty(vm.WaitingAlerts);
            Assert.Equal("Timed", Assert.Single(vm.ActiveAlerts).Text);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void AlertsOverlay_DismissedStartStopAlertDoesNotReappearAndCanStartAgain()
    {
        RunOnDispatcher(() =>
        {
            var definition = Assert.Single(OverlayPresenters.All, item => item.Key == "alerts");
            var now = new DateTime(2026, 11, 1);
            var vm = new AlertsOverlayViewModel(definition, NullOverlayActions.Instance, EmptyOverlayViewSource.Instance,
                () =>
                {
                }, error => Assert.Fail(error), () => now);
            var stun = AlertTriggerPresets.Stun();
            stun.CooldownSeconds = 60;
            var matcher = new TriggerMatcher([stun], "Que");
            var engine = new LogEngine();
            var frame = new OverlayFrameMessage(
                new LogSessionFrame(engine.Snapshot(now), [], false, EngineQuerySnapshot.Capture(engine)),
                now, new TailProgress(0, 0, 0, true));

            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are stunned!"])));
            vm.Receive(frame);
            var row = Assert.Single(vm.Rows);
            Assert.True(row.IsClickable);
            vm.ActivateRowCommand.Execute(row);
            Assert.Empty(vm.Rows);
            Assert.Empty(vm.ActiveAlerts);
            vm.Receive(frame);
            Assert.Empty(vm.Rows);

            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are stunned!"])));
            vm.Receive(frame);
            Assert.Single(vm.ActiveAlerts);
            vm.ActivateRowCommand.Execute(row);
            Assert.Single(vm.ActiveAlerts);
            Assert.Single(vm.Rows);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void AlertsOverlay_DismissingCountdownCancelsItAndAllowsAnotherStart()
    {
        RunOnDispatcher(() =>
        {
            var definition = Assert.Single(OverlayPresenters.All, item => item.Key == "alerts");
            var now = new DateTime(2026, 11, 1);
            int sounds = 0;
            var vm = new AlertsOverlayViewModel(definition, NullOverlayActions.Instance, EmptyOverlayViewSource.Instance,
                () => sounds++, error => Assert.Fail(error), () => now);
            var trigger = AlertTriggerPresets.Stun();
            trigger.DelaySeconds = 5;
            trigger.CooldownSeconds = 60;
            var matcher = new TriggerMatcher([trigger], "Que");
            var engine = new LogEngine();
            var frame = new OverlayFrameMessage(
                new LogSessionFrame(engine.Snapshot(now), [], false, EngineQuerySnapshot.Capture(engine)),
                now, new TailProgress(0, 0, 0, true));

            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are stunned!"])));
            vm.Receive(frame);
            var row = Assert.Single(vm.Rows);
            vm.ActivateRowCommand.Execute(row);
            Assert.Empty(vm.WaitingAlerts);
            Assert.Empty(vm.Rows);
            now = now.AddSeconds(6);
            vm.Receive(new TriggerAlertsMessage([]));
            Assert.Empty(vm.ActiveAlerts);
            Assert.Equal(0, sounds);

            vm.Receive(new TriggerAlertsMessage(matcher.Match(["You are stunned!"])));
            Assert.Single(vm.WaitingAlerts);
            return Task.CompletedTask;
        });
    }

    private static TriggerAlert Alert(string text, bool sound, double seconds = 8)
    {
        var trigger = new AlertTrigger { Name = text, Simple = text, Text = text, Sound = sound, Seconds = seconds };
        return new TriggerAlert(trigger, Regex.Match(text, ".+"), "Que", new DateTime(2026, 11, 1), text);
    }

    /// <summary>Runs <paramref name="test"/> on a fresh STA dispatcher thread so pump awaits resume on it.</summary>
    private static void RunOnDispatcher(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await test();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    dispatcher.InvokeShutdown();
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The dispatcher test timed out.");
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private sealed class FakeFrameReceiver(string name, List<string> log, FrameRequirements requirements) : IOverlayFrameReceiver
    {
        public bool WantsFrames { get; set; } = true;

        public FrameRequirements Requirements
        {
            get
            {
                return requirements;
            }
        }

        public List<OverlayFrameMessage> Frames { get; } = [];

        public void Receive(OverlayFrameMessage message)
        {
            Frames.Add(message);
            log.Add(name);
        }
    }

    private sealed class FakeLogFeed : IOverlayLogFeed
    {
        private readonly LogEngine _engine = new();

        public event Action<LogSessionBatch>? BatchProcessed;

        public event Action<ConsiderEvent, string>? LiveMobConsidered;

        public event Action<ConsiderAssessmentEvent>? LiveConsiderAssessment
        {
            add
            {
            }
            remove
            {
            }
        }

        public event Action<string>? SpellObserved;

        public TailProgress Progress { get; set; } = new(10, 10, 1, true);

        public Task? Completion
        {
            get
            {
                return null;
            }
        }

        public long Revision
        {
            get; set;
        }

        public List<FrameRequirements> Captures { get; } = [];

        public Action? OnCapture
        {
            get; set;
        }

        public IReadOnlyList<TriggerAlert> Alerts { get; set; } = [];

        public int TriggerMatches
        {
            get; private set;
        }

        public async Task<LogSessionFrame> CaptureFrameAsync(FrameRequirements requirements)
        {
            Captures.Add(requirements);
            await Task.Yield();
            OnCapture?.Invoke();
            return new LogSessionFrame(_engine.Snapshot(DateTime.Now), [], false, EngineQuerySnapshot.Capture(_engine));
        }

        public IReadOnlyList<TriggerAlert> MatchTriggers(IReadOnlyList<string> lines)
        {
            TriggerMatches++;
            return Alerts;
        }

        public void RaiseBatch(bool live)
        {
            BatchProcessed?.Invoke(new LogSessionBatch("log", "Que", ["line"], live));
        }

        public void RaiseSpell(string spell)
        {
            SpellObserved?.Invoke(spell);
        }

        public void RaiseConsider(string zone)
        {
            LiveMobConsidered?.Invoke(new ConsiderEvent(DateTime.Now, "a bat", "indifferent", "even", 10, false), zone);
        }
    }
}
