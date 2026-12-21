using System;
using System.Globalization;
using LocalDrop.Core;

namespace LocalDrop.App.ViewModels;

internal static class UiFormat
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string Bytes(long value)
    {
        if (value < 1024) return value.ToString(Ru) + " Б";
        string[] units = { "КБ", "МБ", "ГБ", "ТБ" };
        double v = value;
        var i = -1;
        do
        {
            v /= 1024;
            i++;
        } while (v >= 1024 && i < units.Length - 1);
        var text = v >= 100 ? v.ToString("0", Ru) : v.ToString("0.0", Ru);
        return text + " " + units[i];
    }

    public static string Time(DateTimeOffset value)
    {
        var local = value.ToLocalTime();
        var now = DateTimeOffset.Now;
        if (local.Date == now.Date) return local.ToString("HH:mm", Ru);
        if (local.Year == now.Year) return local.ToString("dd.MM, HH:mm", Ru);
        return local.ToString("dd.MM.yy, HH:mm", Ru);
    }

    public static string Duration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0) return "";
        var total = (int)Math.Ceiling(seconds);
        if (total < 60) return total + " с";
        if (total < 3600) return (total / 60) + " мин " + (total % 60).ToString("00") + " с";
        if (total < 86400) return (total / 3600) + " ч " + ((total % 3600) / 60) + " мин";
        return (total / 86400) + " д " + ((total % 86400) / 3600) + " ч";
    }

    public static string Relative(DateTimeOffset value)
    {
        var delta = DateTimeOffset.Now - value.ToLocalTime();
        if (delta.TotalSeconds < 30) return "только что";
        if (delta.TotalMinutes < 1) return "меньше минуты назад";
        if (delta.TotalHours < 1) return Plural((int)delta.TotalMinutes, "минуту назад", "минуты назад", "минут назад", includeNumber: true);
        if (delta.TotalDays < 1) return Plural((int)delta.TotalHours, "час назад", "часа назад", "часов назад", includeNumber: true);
        if (delta.TotalDays < 30) return Plural((int)delta.TotalDays, "день назад", "дня назад", "дней назад", includeNumber: true);
        return value.ToLocalTime().ToString("dd.MM.yyyy", Ru);
    }

    public static string Plural(int n, string one, string few, string many, bool includeNumber = false)
    {
        var mod10 = n % 10;
        var mod100 = n % 100;
        string word;
        if (mod10 == 1 && mod100 != 11) word = one;
        else if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14)) word = few;
        else word = many;
        return includeNumber ? n.ToString(Ru) + " " + word : word;
    }

    public static string DeviceStatus(DeviceInfo device)
    {
        return device.Online ? "В сети" : "Не в сети · " + Relative(device.LastSeenAt);
    }

    public static string ItemDirection(ItemInfo item) => item.Direction == "out" ? "Отправлено" : "Принято";

    public static string ItemKind(ItemInfo item) => item.Kind == "text" ? "Текст" : "Файл";

    public static string ItemStatus(ItemInfo item)
    {
        if (!item.Available) return "Файл недоступен";
        if (item.Direction == "out")
        {
            if (item.Active) return "Передаётся…";
            return item.DownloadedAt is not null ? "Доставлено" : "Ждёт телефон";
        }
        return "Сохранено";
    }
}
