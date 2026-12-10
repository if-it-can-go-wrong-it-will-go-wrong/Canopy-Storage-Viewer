namespace Canopy.Core;

public static class DriveCapacity
{
    public static string BrushKey(double usedPercent) => usedPercent >= 95 ? "UsageCritical" : usedPercent >= 80 ? "UsageWarning" : "Accent";
    public static string Message(double usedPercent) => usedPercent >= 95
        ? "Критично мало вільного місця — звільніть місце на накопичувачі."
        : usedPercent >= 80 ? "Мало вільного місця — варто запланувати очищення."
        : "Достатній запас вільного місця.";
}
