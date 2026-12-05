package com.example.soundconvertclient

import android.content.pm.PackageManager
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File
import java.io.FileOutputStream
import android.graphics.Bitmap
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.rules.ExternalResource
import org.junit.rules.RuleChain
import android.os.ParcelFileDescriptor
import android.content.pm.ActivityInfo

@RunWith(AndroidJUnit4::class)
class NavigationTest {
    val compose=createAndroidComposeRule<MainActivity>()
    // MIUI can block ActivityScenario's initial background launch. Start the application
    // through the normal shell foreground path before the scenario rule takes ownership.
    private val foreground=object: ExternalResource() {
        override fun before() {
            val descriptor=InstrumentationRegistry.getInstrumentation().uiAutomation.executeShellCommand("am start -W -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -n com.example.soundconvertclient/.MainActivity")
            ParcelFileDescriptor.AutoCloseInputStream(descriptor).use { it.readBytes() }
        }
    }
    @get:Rule val rules: RuleChain=RuleChain.outerRule(foreground).around(compose)
    private fun shell(command: String): String=ParcelFileDescriptor.AutoCloseInputStream(InstrumentationRegistry.getInstrumentation().uiAutomation.executeShellCommand(command)).bufferedReader().use { it.readText().trim() }
    private fun ready() { compose.waitUntil(10000) { compose.onAllNodesWithTag("navigation.workbench").fetchSemanticsNodes().isNotEmpty() } }
    private fun screenshot(name: String) { compose.waitForIdle();val file=File(compose.activity.getExternalFilesDir("screenshots"),"$name.png");FileOutputStream(file).use { InstrumentationRegistry.getInstrumentation().uiAutomation.takeScreenshot().compress(Bitmap.CompressFormat.PNG,100,it) } }
    @Test fun fourTabsAndDetailsRemainNavigable() {
        ready();screenshot("workbench");compose.onNodeWithText("输出与稳定性").performScrollTo().performClick();compose.onNodeWithTag("page.playback").assertExists();screenshot("playback");compose.onNodeWithTag("navigation.back").performClick()
        compose.onNodeWithText("输入设置").performScrollTo().performClick();compose.onNodeWithTag("page.input").assertExists();screenshot("input");compose.onNodeWithTag("navigation.back").performClick()
        compose.onNodeWithTag("navigation.device").performClick();screenshot("device");compose.onNodeWithText("USB 声卡配置").performScrollTo().performClick();screenshot("usb");compose.onNodeWithTag("usb.save").performScrollTo().assertIsNotEnabled();compose.onNodeWithTag("navigation.back").performClick()
        compose.onNodeWithText("网络配置").performScrollTo().performClick();compose.onNodeWithTag("network.apply").assertIsNotEnabled();screenshot("network");compose.onNodeWithTag("navigation.back").performClick()
        compose.onNodeWithText("固件维护").performScrollTo().performClick();screenshot("firmware");compose.onNodeWithTag("firmware.write").performScrollTo().assertIsNotEnabled()
        compose.onNodeWithTag("navigation.diagnostics").performClick();compose.onNodeWithTag("diagnostics.export").assertIsDisplayed();screenshot("diagnostics")
        compose.onNodeWithTag("navigation.settings").performClick();screenshot("settings");compose.onNodeWithTag("settings.exit").performScrollTo().assertIsDisplayed()
    }
    @Test fun invalidManualInputNeverConnects() {
        ready();compose.onNodeWithTag("navigation.device").performClick();compose.onNodeWithTag("device.manual").performClick();compose.onNodeWithTag("manual.connect").assertIsNotEnabled()
        compose.onNodeWithTag("manual.ip").performTextInput("256.1.1.1");compose.onNodeWithTag("manual.connect").assertIsNotEnabled();compose.onNodeWithTag("manual.ip").performTextClearance();compose.onNodeWithTag("manual.ip").performTextInput("192.168.8.2");compose.onNodeWithTag("manual.connect").assertIsEnabled();compose.onNodeWithText("取消").performClick()
    }
    @Test fun launchDoesNotAcquireMicrophoneAndSurvivesRecreation() {
        ready();compose.onNodeWithTag("workbench.capture.toggle").assertIsNotEnabled();assertEquals(PackageManager.PERMISSION_DENIED,compose.activity.checkSelfPermission(android.Manifest.permission.RECORD_AUDIO))
        compose.activityRule.scenario.recreate();ready();compose.onNodeWithTag("session.status").assertTextContains("输入关闭",substring=true)
    }
    @Test fun largeFontAndLandscapeKeepPrimaryControlsReachable() {
        ready();val previous=shell("settings get system font_scale");val originalOrientation=compose.activity.requestedOrientation
        try {
            shell("settings put system font_scale 2.0")
            compose.waitUntil(10000) { compose.activity.resources.configuration.fontScale>1.9f };ready()
            compose.onNodeWithTag("workbench.discover").performScrollTo().assertIsDisplayed();screenshot("workbench-font200")
            compose.onNodeWithTag("navigation.settings").performClick();compose.onNodeWithTag("settings.exit").performScrollTo().assertIsDisplayed();screenshot("settings-font200")
            shell("settings put system font_scale ${if(previous=="null") "1.0" else previous}")
            compose.activityRule.scenario.onActivity { it.requestedOrientation=ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE }
            compose.waitUntil(10000) { compose.activity.resources.configuration.orientation==android.content.res.Configuration.ORIENTATION_LANDSCAPE };ready()
            compose.onNodeWithTag("navigation.device").performClick();compose.onNodeWithTag("device.discover").performScrollTo().assertIsDisplayed();screenshot("device-landscape")
        } finally {
            if(previous=="null") shell("settings delete system font_scale") else shell("settings put system font_scale $previous")
            compose.activityRule.scenario.onActivity { it.requestedOrientation=originalOrientation }
        }
    }
    @Test fun discoveryCanBeCancelledWithoutStartingAudio() {
        ready();compose.onNodeWithTag("navigation.device").performClick();compose.onNodeWithTag("device.discover").performScrollTo().performClick()
        compose.waitUntil(5000) { compose.onAllNodesWithText("取消搜索").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("device.discover").performClick()
        compose.waitUntil(5000) { compose.onAllNodesWithText("搜索声卡").fetchSemanticsNodes().isNotEmpty() }
        compose.onNodeWithTag("session.status").assertTextContains("输入关闭",substring=true)
    }
}
