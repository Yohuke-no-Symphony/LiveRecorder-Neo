namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal sealed class PlatformCollectionPermitException(Exception? inner = null)
    : Exception("The coordinator did not grant a platform collection request permit.", inner);
