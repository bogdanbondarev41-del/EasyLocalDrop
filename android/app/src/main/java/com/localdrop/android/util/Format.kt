package com.localdrop.android.util

import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale
import java.util.UUID
import kotlin.math.roundToLong

private val ru = Locale("ru", "RU")
private val timeFormat = DateTimeFormatter.ofPattern("HH:mm", ru)
private val dateTimeFormat = DateTimeFormatter.ofPattern("d MMM, HH:mm", ru)

fun newGuidN(): String = UUID.randomUUID().toString().replace("-", "")

fun formatBytes(value: Long): String {
    val n = value.coerceAtLeast(0L)
    if (n < 1024L) return "$n Б"
    val units = arrayOf("КБ", "МБ", "ГБ", "ТБ")
    var v = n.toDouble()
    var index = -1
    do {
        v /= 1024.0
        index += 1
    } while (v >= 1024.0 && index < units.lastIndex)
    val digits = if (v >= 100.0) 0 else 1
    val formatted = String.format(ru, "%.${digits}f", v)
    return "$formatted ${units[index]}"
}

fun formatSpeed(bytesPerSecond: Double): String {
    if (bytesPerSecond <= 0.0) return ""
    return "${formatBytes(bytesPerSecond.roundToLong())}/с"
}

fun formatEta(remainingBytes: Long, bytesPerSecond: Double): String {
    if (remainingBytes <= 0L || bytesPerSecond <= 0.0 || bytesPerSecond.isNaN() || bytesPerSecond.isInfinite()) return ""
    val total = kotlin.math.ceil(remainingBytes / bytesPerSecond).toLong().coerceAtLeast(1L)
    return when {
        total < 60L -> "$total с"
        total < 3600L -> "${total / 60} мин ${(total % 60).toString().padStart(2, '0')} с"
        total < 86400L -> "${total / 3600} ч ${(total % 3600) / 60} мин"
        else -> "${total / 86400} д ${(total % 86400) / 3600} ч"
    }
}

fun formatTime(iso: String?): String {
    val instant = runCatching { iso?.let { Instant.parse(it) } }.getOrNull() ?: return ""
    val zone = ZoneId.systemDefault()
    val date = instant.atZone(zone)
    val now = Instant.now().atZone(zone)
    return if (date.toLocalDate() == now.toLocalDate()) {
        timeFormat.format(date)
    } else {
        dateTimeFormat.format(date)
    }
}

fun plural(n: Int, one: String, few: String, many: String): String {
    val mod10 = n % 10
    val mod100 = n % 100
    return when {
        mod10 == 1 && mod100 != 11 -> one
        mod10 in 2..4 && mod100 !in 12..14 -> few
        else -> many
    }
}
