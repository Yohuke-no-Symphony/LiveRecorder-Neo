namespace Yohuke.LiveRecorder.Domain;

/// <summary>按归属主播 UID 对齐公开观测，保留不完整墙的缺失状态。</summary>
public static class AudienceMedalDifference
{
    /// <summary>比较两次观测并返回可证实的变化。</summary>
    public static AudienceMedalChange[] Compare(AudienceMedalSnapshot before, AudienceMedalSnapshot after)
    {
        if (before.Uid != after.Uid || before.Status is not ("Complete" or "Partial" or "WornOnly")
            || after.Status is not ("Complete" or "Partial" or "WornOnly"))
        {
            return [];
        }
        var previous = before.Medals.ToDictionary(item => item.TargetUid);
        var current = after.Medals.ToDictionary(item => item.TargetUid);
        var changes = new List<AudienceMedalChange>();
        foreach (var uid in previous.Keys.Union(current.Keys).Order(StringComparer.Ordinal))
        {
            var old = previous.GetValueOrDefault(uid);
            var item = current.GetValueOrDefault(uid);
            if (old is null)
            {
                changes.Add(new(before.Status == "Complete" ? "Added" : "FirstSeen", uid, null, item!.Level, null, item.Name));
            }
            else if (item is null)
            {
                if (after.Status == "Complete" && before.Status == "Complete")
                {
                    changes.Add(new("Removed", uid, old.Level, null, old.Name, null));
                }
            }
            else
            {
                if (old.Level != item.Level)
                {
                    changes.Add(new("LevelChanged", uid, old.Level, item.Level, old.Name, item.Name));
                }
                if (!string.Equals(old.Name, item.Name, StringComparison.Ordinal))
                {
                    changes.Add(new("Renamed", uid, old.Level, item.Level, old.Name, item.Name));
                }
            }
        }
        return changes.ToArray();
    }
}
