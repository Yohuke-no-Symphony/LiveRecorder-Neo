using Yohuke.LiveRecorder.Application.Bilibili;
using Yohuke.LiveRecorder.Application.Media;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Recording;
using Yohuke.LiveRecorder.Recording.Contracts;
using Yohuke.LiveRecorder.Recording.Worker.Storage;
using Yohuke.LiveRecorder.Transcoding.Contracts;

namespace Yohuke.LiveRecorder.Recording.Worker.Capture;

internal sealed class RecordingRoomRunner : IDisposable
{
    private readonly Lock sync = new();
    private readonly RecordingSpool spool;
    private readonly IRecordingCaptureSource source;
    private readonly Func<WorkerConfiguration, IMediaRecorder> recorders;
    private readonly Func<WorkerConfiguration> configuration;
    private readonly TimeProvider time;
    private readonly Action<WorkerLogEntry> log;
    private readonly CancellationTokenSource cancellation;
    private readonly Dictionary<CancellationTokenSource, Task> cancellationTasks = new();
    private readonly SemaphoreSlim configurationChanged = new(0, 1);
    private readonly RecordingEventArchiveSink eventArchive;
    private RecordingAssignment assignment;
    private RecordingSpoolSession? session;
    private CancellationTokenSource? eventsCancellation;
    private Task events = Task.CompletedTask;
    private string state = "Monitoring";
    private string? errorCode;
    private DateTime? lastMediaAtUtc;
    private bool explicitStop;
    private CancellationTokenSource? activeAttempt;
    private CancellationTokenSource? activeRequest;
    private RecordingInactivityMonitor? inactivity;
    private RecordingSessionLifecycle? lifecycle;
    private RecordingSessionContinuation? continuation;
    private RecordingSessionContinuation? lastClosedContinuation;
    private string? lastCapturedSessionId;
    private RecordingRoomSnapshot? roomSnapshot;
    private bool disposed;

    internal RecordingRoomRunner(RecordingAssignment assignment, RecordingSpool spool, IRecordingCaptureSource source,
        Func<WorkerConfiguration, IMediaRecorder> recorders, Func<WorkerConfiguration> configuration, TimeProvider time,
        Action<WorkerLogEntry> log, CancellationToken cancellationToken)
    {
        this.assignment = assignment;
        this.spool = spool;
        eventArchive = new(spool);
        this.source = source;
        this.recorders = recorders;
        this.configuration = configuration;
        this.time = time;
        this.log = log;
        explicitStop = !assignment.Enabled;
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var previousCaptures = spool.Sessions(assignment.AssignmentId);
        session = previousCaptures.Where(value => !value.State.Descriptor.IsClosed)
            .MaxBy(value => value.State.Descriptor.StartedAtUtc);
        if (session is not null)
        {
            var logicalId = session.State.Descriptor.LogicalSessionId ?? session.State.Descriptor.SessionId;
            foreach (var previous in previousCaptures.Where(value => !value.State.Descriptor.IsClosed
                && value.State.Descriptor.SessionId != session.State.Descriptor.SessionId
                && (value.State.Descriptor.LogicalSessionId ?? value.State.Descriptor.SessionId) == logicalId))
            {
                spool.CloseSession(previous.DirectoryPath, session.State.Descriptor.StartedAtUtc);
            }
        }
        lastMediaAtUtc = session?.State.LastCapturedAtUtc;
        lastCapturedSessionId = previousCaptures.Where(value => value.State.LastCapturedAtUtc is not null
                || value.State.Descriptor.CaptureMode == RecordingCaptureMode.DataOnly)
            .MaxBy(value => value.State.Descriptor.StartedAtUtc)?.State.Descriptor.SessionId;
        continuation = spool.Assignments().FirstOrDefault(value => value.Assignment.AssignmentId == assignment.AssignmentId)?.LastContinuation
            ?? assignment.Continuation;
        if (session is not null)
        {
            continuation = new()
            {
                LogicalSessionId = string.IsNullOrEmpty(session.State.Descriptor.LogicalSessionId)
                    ? session.State.Descriptor.SessionId : session.State.Descriptor.LogicalSessionId,
                StartedAtUtc = session.State.Descriptor.LogicalStartedAtUtc ?? session.State.Descriptor.StartedAtUtc,
                CaptureMode = session.State.Descriptor.CaptureMode,
                Lifecycle = session.State.Descriptor.Lifecycle ?? new()
                {
                    LastMediaReceivedAtUtc = session.State.LastMediaReceivedAtUtc
                }
            };
            if (session.State.LastMediaReceivedAtUtc is { } received
                && (continuation.Lifecycle.Revision == 0 || continuation.Lifecycle.LastMediaReceivedAtUtc is null)
                && (continuation.Lifecycle.LastMediaReceivedAtUtc is null || received > continuation.Lifecycle.LastMediaReceivedAtUtc))
            {
                continuation = continuation with
                {
                    Lifecycle = continuation.Lifecycle with { LastMediaReceivedAtUtc = received }
                };
            }
        }
        else if (continuation?.Lifecycle.EndReason is { } ended && ended != RecordingSessionEndReason.None)
        {
            lastClosedContinuation = continuation;
            continuation = null;
        }
    }

    internal Task Completion { get; private set; } = Task.CompletedTask;
    internal bool IsStopped => Completion.IsCompleted;

    internal void Start() => Completion = RunAsync();

    internal void Update(RecordingAssignment value)
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }
            var changed = assignment.ConfigurationRevision != value.ConfigurationRevision;
            var accountsChanged = !assignment.Accounts.SequenceEqual(value.Accounts);
            var mediaChanged = assignment.CaptureMode != value.CaptureMode || assignment.Quality != value.Quality
                || assignment.SegmentBytes != value.SegmentBytes || assignment.TimeZone != value.TimeZone || accountsChanged;
            assignment = value;
            if (changed)
            {
                lifecycle?.ConfigureMediaCapture(LogicalMediaTimeoutEnabled(value));
                if (mediaChanged && activeAttempt is not null)
                {
                    CancelWhileLocked(activeAttempt);
                }
                if (activeRequest is not null)
                {
                    CancelWhileLocked(activeRequest);
                }
                if (accountsChanged && eventsCancellation is not null)
                {
                    CancelWhileLocked(eventsCancellation);
                }
                if (configurationChanged.CurrentCount == 0)
                {
                    configurationChanged.Release();
                }
            }
            if (!value.Enabled && !explicitStop)
            {
                explicitStop = true;
                CancelWhileLocked(cancellation);
            }
        }
    }

    internal RecordingRoomProgress Snapshot()
    {
        lock (sync)
        {
            return new()
            {
                AssignmentId = assignment.AssignmentId, Generation = assignment.Generation, Token = assignment.Token,
                ConfigurationRevision = assignment.ConfigurationRevision, State = state,
                ErrorCode = errorCode,
                SessionId = lastCapturedSessionId,
                LastCapturedAtUtc = continuation?.CaptureMode == RecordingCaptureMode.DataOnly
                    ? lifecycle?.State.LastObservationAtUtc : lastMediaAtUtc,
                Room = roomSnapshot,
                Continuation = continuation is not null ? continuation with { Lifecycle = lifecycle?.State ?? continuation.Lifecycle }
                    : lastClosedContinuation
            };
        }
    }

    private RecordingAssignment Current()
    {
        lock (sync)
        {
            return assignment;
        }
    }

    private async Task RunAsync()
    {
        var lifetimeToken = cancellation.Token;
        try
        {
            if (session is not null)
            {
                WriteCaptureLog(session, "Recovered the persisted broadcast session.");
            }
            while (!lifetimeToken.IsCancellationRequested)
            {
                var current = Current();
                if (!current.Enabled)
                {
                    break;
                }
                try
                {
                    if (continuation is not null)
                    {
                        lifecycle ??= new(continuation.Lifecycle, time, current.SessionGraceMinutes, current.RecordingTimeoutMinutes,
                            current.CaptureMode, LogicalMediaTimeoutEnabled(current));
                        lifecycle.ConfigureMediaCapture(LogicalMediaTimeoutEnabled(current));
                        if (current.CaptureMode == RecordingCaptureMode.Video && inactivity is null)
                        {
                            var recovered = lifecycle.State;
                            var restored = LogicalMediaTimeoutEnabled(current) ? MediaDeadlineAnchor(recovered) : time.GetUtcNow().UtcDateTime;
                            inactivity = new(TimeSpan.FromMinutes(current.RecordingTimeoutMinutes), time, restored, lifetimeToken);
                        }
                        else if (current.CaptureMode == RecordingCaptureMode.DataOnly && inactivity is not null)
                        {
                            inactivity.Dispose();
                            inactivity = null;
                        }
                        if (current.CaptureMode == RecordingCaptureMode.Video)
                        {
                            inactivity?.Configure(TimeSpan.FromMinutes(current.RecordingTimeoutMinutes));
                        }
                        if (lifecycle.Evaluate(current.SessionGraceMinutes, current.RecordingTimeoutMinutes) != RecordingSessionEndReason.None)
                        {
                            await CloseSessionAsync("The persisted broadcast deadline elapsed; the logical session is complete.");
                            SetState("Monitoring");
                            await Task.Delay(TimeSpan.FromSeconds(2), time, lifetimeToken);
                            continue;
                        }
                        PersistLifecycle();
                    }
                    var token = inactivity?.Token ?? lifetimeToken;
                    var room = await RequestCurrentAsync(current, selected => source.GetRoomAsync(current, selected), token);
                    RecordRoom(room);
                    lock (sync)
                    {
                        lifecycle?.ObserveRoom(room.IsLive, GetLiveTime(room), time.GetUtcNow().UtcDateTime);
                        PersistLifecycle();
                    }
                    if (!room.IsLive)
                    {
                        if (lifecycle?.Evaluate() is { } ended && ended != RecordingSessionEndReason.None)
                        {
                            await CloseSessionAsync("Capture closed after the room remained offline beyond the grace interval.");
                            token = lifetimeToken;
                        }
                        SetState("Monitoring");
                        await WaitForConfigurationAsync(current.MonitorIntervalSeconds, token);
                        continue;
                    }
                    if (lifecycle?.Evaluate() is { } reason && reason != RecordingSessionEndReason.None)
                    {
                        await CloseSessionAsync("Capture closed at the logical broadcast deadline.");
                        token = lifetimeToken;
                    }
                    if (!spool.HasCapacity(configuration(), session?.DirectoryPath))
                    {
                        if (continuation?.CaptureMode == RecordingCaptureMode.DataOnly)
                        {
                            await StopEventsAsync();
                        }
                        SetState("StorageFull", "RecordingStorageFull");
                        await WaitForConfigurationAsync(current.MonitorIntervalSeconds, token);
                        continue;
                    }
                    if (Current().ConfigurationRevision != current.ConfigurationRevision)
                    {
                        continue;
                    }
                    var captureMode = current.CaptureMode;
                    await SwitchCaptureAsync(current, room, lifetimeToken);
                    RecordingSpoolSession activeSession;
                    lock (sync)
                    {
                        if (assignment.ConfigurationRevision != current.ConfigurationRevision)
                        {
                            continue;
                        }
                        activeSession = session ??= CreateSession(current, room, captureMode);
                    }
                    await eventArchive.SwitchAsync(activeSession, CaptureEvents(current), lifetimeToken);
                    StartEvents(activeSession);
                    if (captureMode == RecordingCaptureMode.DataOnly)
                    {
                        lock (sync)
                        {
                            lastCapturedSessionId = activeSession.State.Descriptor.SessionId;
                        }
                        SetState("Recording");
                        await WaitForConfigurationAsync(current.MonitorIntervalSeconds, token);
                        continue;
                    }
                    var stream = await RequestCurrentAsync(current, selected => source.ResolveStreamAsync(current, selected), token);
                    var activeLifecycle = lifecycle!.State;
                    inactivity ??= new(TimeSpan.FromMinutes(current.RecordingTimeoutMinutes), time,
                        LogicalMediaTimeoutEnabled(current) ? MediaDeadlineAnchor(activeLifecycle) : time.GetUtcNow().UtcDateTime, lifetimeToken);
                    await RecordAttemptAsync(current, activeSession, stream, inactivity.Token);
                    SetState("Retrying");
                    WriteCaptureLog(session, "The capture connection ended; room monitoring continues before reconnecting.");
                }
                catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception) when (inactivity is { IsExpired: true })
                {
                    if (CaptureEvents(Current()))
                    {
                        inactivity.Dispose();
                        inactivity = null;
                        SetState("Retrying");
                        WriteCaptureLog(session, "Media timed out; event capture continues in the existing logical broadcast.", "Warning");
                        await WaitForConfigurationAsync(2, lifetimeToken);
                        continue;
                    }
                    lifecycle?.Evaluate();
                    await CloseSessionAsync(FormattableString.Invariant(
                        $"Capture ended after {current.RecordingTimeoutMinutes} minutes without valid media. Room monitoring continues."));
                    SetState("Monitoring");
                }
                catch (Exception error)
                {
                    SetState("Retrying", "RecordingSourceUnavailable");
                    WriteCaptureLog(session, "Recording source will reconnect (" + error.GetType().Name + ").", "Warning");
                }
                await WaitForConfigurationAsync(2, lifetimeToken);
            }
        }
        catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested)
        {
        }
        finally
        {
            Task callbacks;
            lock (sync)
            {
                callbacks = CancelWhileLocked(cancellation);
            }
            try
            {
                await Task.WhenAll(StopEventsAsync(), callbacks);
            }
            finally
            {
                try
                {
                    await eventArchive.DisposeAsync();
                    if (explicitStop)
                    {
                        if (continuation is not null && assignment.EndBroadcastOnStop == true)
                        {
                            lifecycle ??= new(continuation.Lifecycle, time, assignment.SessionGraceMinutes,
                                assignment.RecordingTimeoutMinutes, assignment.CaptureMode, false);
                            lifecycle.StopMonitoring(time.GetUtcNow().UtcDateTime);
                        }
                        PersistLifecycle();
                        if (session is not null)
                        {
                            spool.CloseSession(session.DirectoryPath, CaptureEnd(session));
                            WriteCaptureLog(session, "Capture stopped by the assignment; committed media and events remain queued for upload.");
                        }
                    }
                    else if (session is not null)
                    {
                        WriteCaptureLog(session, "Capture paused for worker shutdown; the open session remains available for recovery.");
                    }
                }
                finally
                {
                    inactivity?.Dispose();
                    inactivity = null;
                    SetState(explicitStop ? "Draining" : "Paused");
                }
            }
        }
    }

    private RecordingSpoolSession CreateSession(RecordingAssignment current, LiveRoomSnapshot room, RecordingCaptureMode captureMode)
    {
        var physicalId = Guid.NewGuid().ToString("N");
        var now = time.GetUtcNow().UtcDateTime;
        var liveTime = GetLiveTime(room);
        continuation ??= new()
        {
            LogicalSessionId = physicalId, StartedAtUtc = now, CaptureMode = captureMode,
            Lifecycle = new() { TimeoutAnchorUtc = now, LiveTime = liveTime }
        };
        continuation = continuation with { CaptureMode = captureMode };
        lifecycle ??= new(continuation.Lifecycle, time, current.SessionGraceMinutes, current.RecordingTimeoutMinutes, captureMode,
            LogicalMediaTimeoutEnabled(current));
        lifecycle.ConfigureMediaCapture(LogicalMediaTimeoutEnabled(current));
        lifecycle.ObserveRoom(true, liveTime, now);
        var capture = spool.CreateSession(current, new()
        {
            SessionId = physicalId, RoomId = current.RoomId, LiveTime = liveTime,
            LogicalSessionId = continuation.LogicalSessionId, LogicalStartedAtUtc = continuation.StartedAtUtc,
            EventOffsetOriginUtc = continuation.StartedAtUtc,
            Lifecycle = lifecycle.State, StartedAtUtc = now, Title = room.Title,
            StreamerName = room.Name, StreamerUid = room.Uid, CoverUrl = room.CoverUrl,
            HasDanmu = CaptureEvents(current),
            CaptureMode = captureMode
        }, configuration().TempDirectory);
        WriteCaptureLog(capture, captureMode == RecordingCaptureMode.DataOnly
            ? "Created a broadcast session for event capture." : "Created a broadcast session; waiting for valid media.");
        return capture;
    }

    private async Task RecordAttemptAsync(RecordingAssignment current, RecordingSpoolSession activeSession,
        LiveStreamDescriptor stream, CancellationToken cancellationToken)
    {
        var selected = configuration();
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (sync)
        {
            if (assignment.ConfigurationRevision != current.ConfigurationRevision || attempt.IsCancellationRequested)
            {
                return;
            }
            activeAttempt = attempt;
        }
        var started = time.GetUtcNow().UtcDateTime;
        var progress = new RecordingAttemptProgress(inactivity!);
        var committedMedia = new Dictionary<string, (long Bytes, double Duration)>();
        progress.Activate(new RecordingProgress(update =>
        {
            spool.RecordMedia(activeSession.DirectoryPath, update);
            if (progress.HasMedia && update.Kind == "Committed" && update.CommitSnapshot is { DurationMs: > 0 } commit)
            {
                bool changed;
                bool resumed;
                lock (sync)
                {
                    var previous = committedMedia.GetValueOrDefault(update.SegmentId);
                    if (update.CommittedBytes > previous.Bytes && update.DurationMs > previous.Duration)
                    {
                        var received = update.LastMediaReceivedAtUtc ?? commit.LastMediaReceivedAtUtc ?? time.GetUtcNow().UtcDateTime;
                        lifecycle?.ReportMedia(received);
                        committedMedia[update.SegmentId] = (update.CommittedBytes, update.DurationMs);
                        PersistLifecycle();
                    }
                    changed = state != "Recording";
                    resumed = lastMediaAtUtc is not null;
                    lastMediaAtUtc = activeSession.State.Descriptor.StartedAtUtc.AddMilliseconds(commit.StartOffsetMs + commit.DurationMs);
                    lastCapturedSessionId = activeSession.State.Descriptor.SessionId;
                    state = "Recording";
                    errorCode = null;
                    if (events.IsCompleted && !attempt.IsCancellationRequested)
                    {
                        StartEvents(activeSession);
                    }
                }
                if (changed)
                {
                    WriteCaptureLog(activeSession, resumed ? "Media capture resumed in the existing broadcast session."
                        : "Received the first committed media for the broadcast session.");
                }
            }
        }));
        var recording = Task.CompletedTask;
        var monitor = Task.CompletedTask;
        try
        {
            WriteCaptureLog(activeSession, "Opening a capture connection.");
            recording = recorders(selected).RecordAsync(new()
            {
                SessionId = activeSession.State.Descriptor.SessionId, AttemptId = Guid.NewGuid().ToString("N"),
                RoomId = current.RoomId, StreamUrl = stream.Url, Headers = stream.Headers.ToDictionary(),
                OutputDirectory = activeSession.DirectoryPath, Title = activeSession.State.Descriptor.Title,
                MaxSegmentBytes = RecordingSegmentPolicy.MaximumBytes(selected, current),
                StartedAtUtc = started, SessionStartedAtUtc = activeSession.State.Descriptor.StartedAtUtc,
                FileTimeZoneId = current.TimeZone, CaptureCommitSnapshots = true
            }, progress, attempt.Token);
            monitor = MonitorAttemptAsync(activeSession, attempt.Token);
            await Task.WhenAny(recording, monitor);
        }
        finally
        {
            Task callbacks;
            lock (sync)
            {
                activeAttempt = null;
                callbacks = CancelWhileLocked(attempt);
            }
            try
            {
                await Task.WhenAll(recording, monitor, callbacks);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }
            finally
            {
                lock (sync)
                {
                    cancellationTasks.Remove(attempt);
                }
            }
        }
    }

    private async Task MonitorAttemptAsync(RecordingSpoolSession activeSession, CancellationToken cancellationToken)
    {
        var nextRoomCheck = time.GetUtcNow();
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), time, cancellationToken);
            var current = Current();
            await eventArchive.SwitchAsync(activeSession, CaptureEvents(current), cancellationToken);
            inactivity?.Configure(TimeSpan.FromMinutes(current.RecordingTimeoutMinutes));
            if (lifecycle?.Evaluate(current.SessionGraceMinutes, current.RecordingTimeoutMinutes) is { } ended
                && ended != RecordingSessionEndReason.None)
            {
                return;
            }
            if (!spool.HasCapacity(configuration(), activeSession.DirectoryPath))
            {
                SetState("StorageFull", "RecordingStorageFull");
                return;
            }
            if (time.GetUtcNow() < nextRoomCheck)
            {
                continue;
            }
            nextRoomCheck = time.GetUtcNow().AddSeconds(Math.Clamp(current.MonitorIntervalSeconds, 1, 300));
            try
            {
                var room = await RequestCurrentAsync(current, selected => source.GetRoomAsync(current, selected), cancellationToken);
                RecordRoom(room);
                lock (sync)
                {
                    lifecycle?.ObserveRoom(room.IsLive, GetLiveTime(room), time.GetUtcNow().UtcDateTime);
                    PersistLifecycle();
                }
                if (!room.IsLive)
                {
                    return;
                }
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                WriteCaptureLog(activeSession, "Room monitoring is unavailable; the current media connection continues (" + error.GetType().Name + ").", "Warning");
            }
        }
    }

    private void StartEvents(RecordingSpoolSession activeSession)
    {
        lock (sync)
        {
            if (!events.IsCompleted || cancellation.IsCancellationRequested)
            {
                return;
            }
            eventsCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            if (activeSession.State.Descriptor.CaptureMode == RecordingCaptureMode.DataOnly || assignment.RecordDanmu)
            {
                spool.UpdateSession(activeSession.DirectoryPath, value => value.Descriptor = value.Descriptor with { HasDanmu = true });
            }
            events = RunEventsAsync(activeSession, eventsCancellation);
        }
    }

    private async Task RunEventsAsync(RecordingSpoolSession activeSession, CancellationTokenSource selected)
    {
        try
        {
            await CaptureEventsAsync(activeSession, selected.Token);
        }
        finally
        {
            Task callbacks;
            lock (sync)
            {
                if (eventsCancellation == selected)
                {
                    eventsCancellation = null;
                }
                callbacks = CancelWhileLocked(selected);
            }
            try
            {
                await callbacks;
            }
            finally
            {
                lock (sync)
                {
                    cancellationTasks.Remove(selected);
                    selected.Dispose();
                }
            }
        }
    }

    private async Task CaptureEventsAsync(RecordingSpoolSession activeSession, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                WriteCaptureLog(activeSession, "Opening an event capture connection.");
                await source.SubscribeEventsAsync(Current(), async (item, token) =>
                {
                    item.ReceivedAtUtc = item.ReceivedAtUtc == default ? time.GetUtcNow().UtcDateTime : item.ReceivedAtUtc;
                    if (item.Kind == "RoomState" && item.Command is "LIVE" or "PREPARING")
                    {
                        lock (sync)
                        {
                            var before = lifecycle?.State;
                            lifecycle?.ObserveSignal(item.Command, item.ReceivedAtUtc);
                            var observed = lifecycle?.State;
                            PersistLifecycle();
                            if (item.Command == "PREPARING" && observed?.LastObservedIsLive == false
                                && observed.LastObservationAtUtc == item.ReceivedAtUtc
                                && before?.LastObservationAtUtc != observed.LastObservationAtUtc)
                            {
                                if (activeAttempt is not null)
                                {
                                    CancelWhileLocked(activeAttempt);
                                }
                            }
                        }
                    }
                    await eventArchive.WriteAsync(item, token);
                }, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                WriteCaptureLog(activeSession, "The event archive will reconnect; committed events remain in the spool (" + error.GetType().Name + ").", "Warning");
            }
            await Task.Delay(TimeSpan.FromSeconds(2), time, cancellationToken);
        }
    }

    private async Task StopEventsAsync()
    {
        Task pending;
        Task callbacks;
        lock (sync)
        {
            pending = events;
            callbacks = eventsCancellation is { } selected ? CancelWhileLocked(selected) : Task.CompletedTask;
        }
        try
        {
            await Task.WhenAll(pending, callbacks);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private Task CancelWhileLocked(CancellationTokenSource source)
    {
        if (!cancellationTasks.TryGetValue(source, out var pending))
        {
            pending = source.CancelAsync();
            cancellationTasks.Add(source, pending);
        }
        return pending;
    }

    private async Task CloseSessionAsync(string message)
    {
        await StopEventsAsync();
        await eventArchive.SwitchAsync(null, false, CancellationToken.None);
        RecordingInactivityMonitor? monitor;
        lock (sync)
        {
            PersistLifecycle();
            lastClosedContinuation = continuation;
            if (session is not null)
            {
                spool.CloseSession(session.DirectoryPath, CaptureEnd(session));
                WriteCaptureLog(session, message);
                session = null;
                lastMediaAtUtc = null;
            }
            monitor = inactivity;
            inactivity = null;
            lifecycle = null;
            continuation = null;
        }
        monitor?.Dispose();
    }

    private void PersistLifecycle()
    {
        lock (sync)
        {
            if (lifecycle is null || continuation is null)
            {
                return;
            }
            var snapshot = lifecycle.State;
            continuation = continuation with { Lifecycle = snapshot };
            if (session is not null)
            {
                spool.UpdateSession(session.DirectoryPath, value =>
                {
                    value.Descriptor = value.Descriptor with { Lifecycle = snapshot };
                    value.LastMediaReceivedAtUtc = snapshot.LastMediaReceivedAtUtc;
                    if (CaptureEvents(assignment))
                    {
                        value.LastCapturedAtUtc = snapshot.LastObservationAtUtc;
                    }
                });
            }
            spool.SaveContinuation(assignment.AssignmentId, continuation);
        }
    }

    private DateTime CaptureEnd(RecordingSpoolSession capture)
    {
        var ended = CaptureEvents(Current()) || capture.State.Descriptor.CaptureMode == RecordingCaptureMode.DataOnly
            ? lifecycle?.State.EndedAtUtc : lastMediaAtUtc;
        var end = ended ?? time.GetUtcNow().UtcDateTime;
        return end < capture.State.Descriptor.StartedAtUtc ? capture.State.Descriptor.StartedAtUtc : end;
    }

    private static long GetLiveTime(LiveRoomSnapshot room) => room.LiveStartedAtUtc is { } started
        ? new DateTimeOffset(started).ToUnixTimeSeconds() : 0;

    private static bool CaptureEvents(RecordingAssignment current) => current.CaptureMode == RecordingCaptureMode.DataOnly || current.RecordDanmu;

    private static bool LogicalMediaTimeoutEnabled(RecordingAssignment current) =>
        current.CaptureMode == RecordingCaptureMode.Video && !CaptureEvents(current);

    private static DateTime? MediaDeadlineAnchor(RecordingSessionLifecycleState lifecycle) =>
        lifecycle.TimeoutAnchorUtc > lifecycle.LastMediaReceivedAtUtc ? lifecycle.TimeoutAnchorUtc
            : lifecycle.LastMediaReceivedAtUtc ?? lifecycle.TimeoutAnchorUtc;

    private async Task SwitchCaptureAsync(RecordingAssignment current, LiveRoomSnapshot room, CancellationToken ct)
    {
        RecordingSpoolSession? previous;
        RecordingSpoolSession next;
        lock (sync)
        {
            previous = session;
            if (previous is null || previous.State.Descriptor.CaptureMode == current.CaptureMode ||
                assignment.ConfigurationRevision != current.ConfigurationRevision)
            {
                return;
            }
            PersistLifecycle();
            session = next = CreateSession(current, room, current.CaptureMode);
            lastCapturedSessionId = next.State.Descriptor.SessionId;
        }
        await eventArchive.SwitchAsync(next, CaptureEvents(current), ct);
        spool.CloseSession(previous.DirectoryPath, next.State.Descriptor.StartedAtUtc);
        WriteCaptureLog(next, "Changed the capture mode in the existing logical broadcast; the event connection remains active.");
        PersistLifecycle();
    }

    private async Task WaitForConfigurationAsync(int seconds, CancellationToken ct)
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delay = Task.Delay(TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 300)), time, wake.Token);
        var changed = configurationChanged.WaitAsync(wake.Token);
        await Task.WhenAny(delay, changed);
        await wake.CancelAsync();
        try
        {
            await Task.WhenAll(delay, changed);
        }
        catch (OperationCanceledException)
        {
        }
        ct.ThrowIfCancellationRequested();
    }

    private async Task<T> RequestCurrentAsync<T>(RecordingAssignment current, Func<CancellationToken, Task<T>> execute, CancellationToken ct)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (sync)
        {
            if (assignment.ConfigurationRevision != current.ConfigurationRevision)
            {
                throw new OperationCanceledException("The recording configuration changed.");
            }
            activeRequest = request;
        }
        try
        {
            var result = await execute(request.Token);
            request.Token.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            Task callbacks;
            lock (sync)
            {
                if (activeRequest == request)
                {
                    activeRequest = null;
                }
                callbacks = CancelWhileLocked(request);
            }
            try
            {
                await callbacks;
            }
            finally
            {
                lock (sync)
                {
                    cancellationTasks.Remove(request);
                }
            }
        }
    }

    private void SetState(string value, string? error = null)
    {
        RecordingSpoolSession? selected;
        bool changed;
        lock (sync)
        {
            changed = state != value || errorCode != error;
            state = value;
            errorCode = error;
            selected = session;
        }
        if (changed && value == "StorageFull")
        {
            WriteCaptureLog(selected, "Capture is waiting for available spool capacity; committed data remain preserved.", "Warning");
        }
    }

    private void WriteCaptureLog(RecordingSpoolSession? selected, string message, string level = "Information")
    {
        log(new()
        {
            TimestampUtc = time.GetUtcNow().UtcDateTime, JobId = selected?.State.Descriptor.SessionId,
            Stage = selected is null ? null : "Capturing", Level = level, Message = message
        });
    }

    private void RecordRoom(LiveRoomSnapshot value)
    {
        lock (sync)
        {
            roomSnapshot = new()
            {
                RoomId = value.RoomId, Uid = value.Uid, Name = value.Name, AvatarUrl = value.AvatarUrl,
                IsLive = value.IsLive, CheckedAtUtc = time.GetUtcNow().UtcDateTime
            };
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            cancellation.Dispose();
            configurationChanged.Dispose();
        }
    }
}
