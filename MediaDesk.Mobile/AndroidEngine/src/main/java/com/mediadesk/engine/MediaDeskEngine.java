package com.mediadesk.engine;

import android.content.Context;
import com.chaquo.python.Python;
import com.chaquo.python.android.AndroidPlatform;

public final class MediaDeskEngine {
    private MediaDeskEngine() {}

    public static String download(Context context, String request) {
        synchronized (MediaDeskEngine.class) {
            if (!Python.isStarted()) {
                Python.start(new AndroidPlatform(context.getApplicationContext()));
            }
        }
        return Python.getInstance().getModule("mediadesk_engine")
            .callAttr("download", request).toString();
    }
}
