namespace ModernLauncher.Services;

internal static class TimeText
{
    /// <summary>Short Japanese description such as "3時間前" or "2日前".</summary>
    public static string Age(DateTime when, DateTime now)
    {
        var age = now - when;
        if (age < TimeSpan.FromMinutes(1)) return "たった今";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes}分前";
        if (age < TimeSpan.FromDays(1)) return $"{(int)age.TotalHours}時間前";
        return $"{(int)age.TotalDays}日前";
    }
}
