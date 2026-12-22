package ly.count.unity.push;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.graphics.BitmapFactory;
import android.graphics.Color;
import android.media.AudioAttributes;
import android.net.Uri;
import android.os.Build;
import android.text.TextUtils;

import com.google.android.gms.tasks.OnCompleteListener;
import com.google.android.gms.tasks.Task;
import com.google.firebase.messaging.FirebaseMessaging;
import com.google.firebase.messaging.FirebaseMessagingService;
import com.google.firebase.messaging.RemoteMessage;

import org.json.JSONObject;

import java.util.Map;

public class RemoteNotificationsService extends FirebaseMessagingService {

    /**
     * Asks Firebase for the token of this device and passes it to the game. Called by the Unity part of the SDK.
     */
    public void getToken() {
        try {
            FirebaseMessaging.getInstance().getToken().addOnCompleteListener(new OnCompleteListener<String>() {
                @Override
                public void onComplete(Task<String> task) {
                    if (!task.isSuccessful()) {
                        CountlyPushPlugin.log("Getting the Firebase token failed", task.getException(), CountlyPushPlugin.LogLevel.ERROR);
                        return;
                    }
                    CountlyPushPlugin.sendToUnity("OnTokenResult", task.getResult());
                }
            });
        } catch (IllegalStateException e) {
            CountlyPushPlugin.log("Firebase is not set up. Add the google-services.xml of your Firebase project to res/values of the Notifications.androidlib folder.", e, CountlyPushPlugin.LogLevel.ERROR);
        }
    }

    @Override
    public void onNewToken(String token) {
        CountlyPushPlugin.sendToUnity("OnTokenResult", token);
    }

    /**
     * Passes every data message to the game, and shows the ones that Countly sent with a title or a text.
     */
    @Override
    public void onMessageReceived(RemoteMessage remoteMessage) {
        Map<String, String> data = remoteMessage.getData();
        CountlyPushPlugin.log("Message id: " + remoteMessage.getMessageId() + ", from: " + remoteMessage.getFrom() + ", data: " + data, CountlyPushPlugin.LogLevel.DEBUG);
        if (data.isEmpty()) {
            return;
        }
        CountlyPushPlugin.sendToUnity("OnNotificationReceived", new JSONObject(data).toString());

        CountlyPushPlugin.Message message = CountlyPushPlugin.decodeMessage(data);
        if (message != null && !(TextUtils.isEmpty(message.getTitle()) && TextUtils.isEmpty(message.getMessage()))) {
            showNotification(message);
        }
    }

    private void showNotification(CountlyPushPlugin.Message message) {
        NotificationManager notificationManager = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
        // By name, as the number of a resource can change with the next version of the app, but the channel stays
        Uri sound = Uri.parse("android.resource://" + getPackageName() + "/raw/" + getResources().getResourceEntryName(R.raw.boing));

        Notification.Builder builder;
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            createNotificationChannel(notificationManager, sound);
            builder = new Notification.Builder(this, CountlyPushPlugin.CHANNEL_ID);
        } else {
            builder = new Notification.Builder(this).setSound(sound);
        }

        builder.setAutoCancel(true)
                .setSmallIcon(R.drawable.ic_stat)
                .setLargeIcon(BitmapFactory.decodeResource(getResources(), R.drawable.ic_stat))
                .setContentTitle(message.getTitle())
                .setContentText(message.getMessage())
                .setContentIntent(tapIntent(message, 0));
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
            builder.setColor(getResources().getColor(R.color.color_notification));
        }

        for (CountlyPushPlugin.Message.Button button : message.getButtons()) {
            builder.addAction(button.getIcon(), button.getTitle(), tapIntent(message, button.getIndex()));
        }

        notificationManager.notify(message.getId(), 0, builder.build());
    }

    /**
     * The intent of a tap on the notification or on one of its buttons. Its action makes it different from the intents
     * of the other parts and messages, or Android would use one intent for all of them.
     *
     * @param index 0 for the notification itself, otherwise the index of a button
     */
    private PendingIntent tapIntent(CountlyPushPlugin.Message message, int index) {
        Intent intent = new Intent(this, NotificationActivity.class);
        intent.setAction(message.getId() + "." + index);
        intent.putExtra(CountlyPushPlugin.EXTRA_MESSAGE, message);
        intent.putExtra(CountlyPushPlugin.EXTRA_ACTION_INDEX, index);

        int immutable = Build.VERSION.SDK_INT >= Build.VERSION_CODES.M ? PendingIntent.FLAG_IMMUTABLE : 0;
        return PendingIntent.getActivity(this, 0, intent, PendingIntent.FLAG_UPDATE_CURRENT | immutable);
    }

    /**
     * Creates the notification channel. A channel that exists keeps its settings, as the user can change them.
     */
    private void createNotificationChannel(NotificationManager notificationManager, Uri sound) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) {
            return;
        }
        NotificationChannel channel = new NotificationChannel(CountlyPushPlugin.CHANNEL_ID, getString(R.string.countly_hannel_name), NotificationManager.IMPORTANCE_DEFAULT);
        channel.setDescription(getString(R.string.countly_channel_description));
        channel.setLightColor(Color.GREEN);
        channel.setSound(sound, new AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_NOTIFICATION).build());
        notificationManager.createNotificationChannel(channel);
    }
}
