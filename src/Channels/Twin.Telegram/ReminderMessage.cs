using System.Globalization;

namespace Twin.Telegram;

/// <summary>A reminder the Brain says is due. <c>Late</c> is true when it was missed (service off, channel down).</summary>
public sealed record ReminderDto(Guid Id, string Text, DateTimeOffset DueAt, bool Late);

/// <summary>A reminder that is still to come, as the Brain lists it.</summary>
public sealed record UpcomingReminderDto(Guid Id, string Text, DateTimeOffset DueAt, string? Repeat);

public static class ReminderMessage
{
    /// <summary>One line of the list: when (in the user's time), what, and how often. Same on every language, like the reminder itself.</summary>
    public static string FormatUpcoming(UpcomingReminderDto reminder, TimeZoneInfo zone) =>
        $"⏰ {TimeZoneInfo.ConvertTime(reminder.DueAt, zone).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture)} · {reminder.Text}{(reminder.Repeat is null ? "" : $" ({reminder.Repeat})")}";

    /// <summary>Two buttons under a reminder: again in 10 minutes or in an hour. No words, so they read the same in every language.</summary>
    public static global::Telegram.Bot.Types.ReplyMarkups.InlineKeyboardMarkup SnoozeButtons(ReminderDto reminder) =>
        new([[
            global::Telegram.Bot.Types.ReplyMarkups.InlineKeyboardButton.WithCallbackData("⏰ +10 min", TelegramProtocol.FormatSnoozeCallback(reminder.Id, 10)),
            global::Telegram.Bot.Types.ReplyMarkups.InlineKeyboardButton.WithCallbackData("⏰ +1 h", TelegramProtocol.FormatSnoozeCallback(reminder.Id, 60)),
        ]]);

    /// <summary>No words of its own, so it reads the same in every bot language: a late reminder carries the time it was meant for.</summary>
    public static string Format(ReminderDto reminder, TimeZoneInfo zone) =>
        reminder.Late
            ? $"⏰ {TimeZoneInfo.ConvertTime(reminder.DueAt, zone).ToString("dd/MM HH:mm", CultureInfo.InvariantCulture)} · {reminder.Text}"
            : $"⏰ {reminder.Text}";
}
