package com.localdrop.android.util

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import com.localdrop.android.MainActivity
import com.localdrop.android.R
import com.localdrop.android.data.PhoneItem

class NotificationHelper(private val context: Context) {
    private val manager = context.getSystemService(NotificationManager::class.java)

    init {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val channel = NotificationChannel(
                CHANNEL_ID,
                "Новое с ПК",
                NotificationManager.IMPORTANCE_HIGH,
            ).apply {
                description = "Файлы и текст, которые ПК отправил на телефон"
            }
            manager.createNotificationChannel(channel)
        }
    }

    fun notifyIncoming(item: PhoneItem) {
        if (Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) !=
            PackageManager.PERMISSION_GRANTED
        ) {
            return
        }
        val open = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
        }
        val pending = PendingIntent.getActivity(
            context,
            0,
            open,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val title = if (item.isText) "Новый текст с ПК" else "Новый файл с ПК"
        val builder = NotificationCompat.Builder(context, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(title)
            .setContentText(item.name)
            .setStyle(NotificationCompat.BigTextStyle().bigText(item.snippet?.take(220) ?: item.name))
            .setContentIntent(pending)
            .setAutoCancel(true)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setCategory(NotificationCompat.CATEGORY_MESSAGE)
        manager.notify(item.id.hashCode(), builder.build())
    }

    companion object {
        const val CHANNEL_ID = "incoming_from_pc"
    }
}
