package ly.count.unity.push;

import android.app.Activity;
import android.app.NotificationManager;
import android.content.ActivityNotFoundException;
import android.content.Context;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;

import org.json.JSONException;
import org.json.JSONObject;

import static ly.count.unity.push.CountlyPushPlugin.EXTRA_ACTION_INDEX;
import static ly.count.unity.push.CountlyPushPlugin.EXTRA_MESSAGE;

/**
 * Handles a tap on a notification or on one of its buttons, and closes at once. Android 12 and later let a notification
 * open an app only through an activity, not through a broadcast receiver.
 */
public class NotificationActivity extends Activity {

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        handleTap(getIntent());
        finish();
    }

    /**
     * Stores the tap, so that the SDK records it now or at the next start of the game, removes the notification, opens
     * the link or the game, and tells the game which part was tapped.
     */
    private void handleTap(Intent intent) {
        CountlyPushPlugin.Message message = intent.getParcelableExtra(EXTRA_MESSAGE);
        if (message == null) {
            CountlyPushPlugin.log("Tap without a message", CountlyPushPlugin.LogLevel.WARNING);
            return;
        }

        int index = intent.getIntExtra(EXTRA_ACTION_INDEX, 0);
        MessageStore.init(getApplicationContext());
        MessageStore.storeMessageData(message.getId(), Integer.toString(index));
        ((NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE)).cancel(message.getId(), 0);

        if (!openLink(message.getLink(index))) {
            openGame();
        }

        try {
            JSONObject data = new JSONObject(message.getData());
            data.put("click_index", index);
            CountlyPushPlugin.sendToUnity("OnNotificationClicked", data.toString());
        } catch (JSONException e) {
            CountlyPushPlugin.log("Could not pass the tap to the game", e, CountlyPushPlugin.LogLevel.ERROR);
        }
    }

    /**
     * @return whether there is a link and an app that opens it
     */
    private boolean openLink(Uri link) {
        if (link == null || link.toString().isEmpty()) {
            return false;
        }
        if (!CountlyPushPlugin.isLinkAllowed(link)) {
            CountlyPushPlugin.log("Refused link: " + link, CountlyPushPlugin.LogLevel.WARNING);
            return false;
        }

        try {
            startActivity(new Intent(Intent.ACTION_VIEW, link).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
            return true;
        } catch (ActivityNotFoundException e) {
            CountlyPushPlugin.log("No app opens the link: " + link, e, CountlyPushPlugin.LogLevel.WARNING);
            return false;
        }
    }

    private void openGame() {
        Intent launch = getPackageManager().getLaunchIntentForPackage(getPackageName());
        if (launch != null) {
            startActivity(launch);
        }
    }
}
