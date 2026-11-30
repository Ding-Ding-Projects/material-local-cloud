using LocalCloud.Core;
using LocalCloud.Schedules;

namespace LocalCloud.Services.Events;

/// <summary>Reads a schedule expression and reports a bad one in the shape EventBridge uses.</summary>
internal static class Schedule
{
    public static ScheduleExpression Parse(string text)
    {
        try { return ScheduleExpression.Parse(text); }
        catch (ScheduleException e) { throw new AwsException("ValidationException", "Parameter ScheduleExpression is not valid. " + e.Message); }
    }
}
