package app.tutun

import android.Manifest
import android.content.Intent
import android.os.Build
import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.assertTrue
import org.junit.Test

class ConnectionControlDeviceTests {
    @Test fun stalledProbeHelperIsKilledWithinTheGracePeriod() {
        val ctx = InstrumentationRegistry.getInstrumentation().targetContext
        val child = SingBoxHelper.Running.launch(listOf("/system/bin/sh", "-c",
            "echo ready; kill -STOP \$\$; exec sleep 60"), ctx.cacheDir, "stopped-test")
        try {
            val deadline = android.os.SystemClock.elapsedRealtime() + 5000
            while (!child.tail().contains("ready") && android.os.SystemClock.elapsedRealtime() < deadline) Thread.sleep(20)
            assertTrue(child.tail().contains("ready"))
            val start = android.os.SystemClock.elapsedRealtime()
            child.stop()
            assertTrue(!child.alive)
            assertTrue(android.os.SystemClock.elapsedRealtime() - start < 4500)
        } finally { if (child.alive) child.stop() }
    }

    @Test fun mainActionFollowsServiceState() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val ctx = instrumentation.targetContext
        val ui = instrumentation.uiAutomation
        if (Build.VERSION.SDK_INT >= 33) ui.grantRuntimePermission(ctx.packageName, Manifest.permission.POST_NOTIFICATIONS)
        if (Repo.appliedSettings.value.hwidConsentVersion < 1) Repo.chooseHWID(false)
        val original = VpnState.status.value
        val activity = instrumentation.startActivitySync(Intent(ctx, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        fun matches(n: AccessibilityNodeInfo?, label: String, enabled: Boolean): Boolean {
            if (n == null) return false
            if (n.text?.toString() == label) {
                var ancestor: AccessibilityNodeInfo? = n
                while (ancestor != null) {
                    if (ancestor.isClickable || ancestor.className == "android.widget.Button") return ancestor.isEnabled == enabled
                    ancestor = ancestor.parent
                }
            }
            return (0 until n.childCount).any { matches(n.getChild(it), label, enabled) }
        }
        try {
            for ((state, key, enabled) in listOf(
                Triple(VpnStatus.STARTING, "Подключение…", false),
                Triple(VpnStatus.RECONNECTING, "Переподключение…", false),
                Triple(VpnStatus.RUNNING, "Отключить", true),
                Triple(VpnStatus.FAILED, "Повторить подключение", true),
                Triple(VpnStatus.STOPPED, "Подключить", true)
            )) {
                VpnState.status.value = state
                val deadline = android.os.SystemClock.elapsedRealtime() + 5000
                while (!matches(ui.rootInActiveWindow, tr(key), enabled) && android.os.SystemClock.elapsedRealtime() < deadline) Thread.sleep(50)
                assertTrue(state.name, matches(ui.rootInActiveWindow, tr(key), enabled))
            }
        } finally {
            VpnState.status.value = original
            instrumentation.runOnMainSync { activity.finish() }
        }
    }
}
