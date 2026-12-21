package com.localdrop.android

import android.view.ViewGroup
import androidx.test.core.app.ApplicationProvider
import com.localdrop.android.data.LocalDropApi
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import android.os.Looper

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w411dp-h891dp-xhdpi")
class MainActivitySmokeTest {
    @Test
    fun mainActivityLaunchesWithoutCrash() {
        val controller = Robolectric.buildActivity(MainActivity::class.java).setup()
        shadowOf(Looper.getMainLooper()).idle()
        val activity = controller.get()
        assertNotNull(activity)
        assertTrue(activity.window.decorView is ViewGroup)
        controller.pause().stop().destroy()
    }

    @Test
    fun deviceDisplayNameWithoutCrash() {
        assertTrue(LocalDropApi.deviceDisplayName().isNotBlank())
        assertTrue(ApplicationProvider.getApplicationContext<android.app.Application>() != null)
    }
}
