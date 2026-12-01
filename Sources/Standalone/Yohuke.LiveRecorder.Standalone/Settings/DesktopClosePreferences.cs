using System.Text.Json;

namespace Yohuke.LiveRecorder.Standalone;

internal sealed class DesktopClosePreferences
{
    private readonly Lock gate = new();
    private readonly string file;
    private volatile DesktopCloseBehavior behavior = DesktopCloseBehavior.Ask;

    internal DesktopCloseBehavior Behavior => behavior;

    internal DesktopClosePreferences() : this(DesktopRuntime.DefaultPreferences)
    {
    }

    internal DesktopClosePreferences(string directory)
    {
        file = Path.Combine(directory, "close-behavior.json");
        try
        {
            if (File.Exists(file))
            {
                var saved = StandaloneFiles.Read<DesktopCloseBehavior>(file);
                if (Enum.IsDefined(saved))
                {
                    behavior = saved;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            behavior = DesktopCloseBehavior.Ask;
        }
    }

    internal void Set(DesktopCloseBehavior value)
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }
        lock (gate)
        {
            StandaloneFiles.Save(file, value);
            behavior = value;
        }
    }
}
