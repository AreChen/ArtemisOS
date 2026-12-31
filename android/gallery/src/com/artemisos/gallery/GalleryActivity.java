package com.artemisos.gallery;

import android.Manifest;
import android.app.Activity;
import android.content.Intent;
import android.content.pm.ActivityInfo;
import android.content.pm.PackageManager;
import android.content.res.ColorStateList;
import android.database.ContentObserver;
import android.graphics.Bitmap;
import android.graphics.Color;
import android.graphics.ImageDecoder;
import android.graphics.Matrix;
import android.graphics.SurfaceTexture;
import android.graphics.Typeface;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.graphics.drawable.StateListDrawable;
import android.media.AudioAttributes;
import android.media.MediaPlayer;
import android.net.Uri;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.text.TextUtils;
import android.util.LruCache;
import android.util.Size;
import android.view.GestureDetector;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.ScaleGestureDetector;
import android.view.Surface;
import android.view.TextureView;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.widget.BaseAdapter;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.GridView;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.RadioButton;
import android.widget.RadioGroup;
import android.widget.ScrollView;
import android.widget.SeekBar;
import android.widget.TextView;

import java.io.IOException;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;

public final class GalleryActivity extends Activity {
    private static final int MEDIA_PERMISSION = 1;
    private int background;
    private int panel;
    private int well;
    private int text;
    private int muted;
    private int accent;
    private int onAccent;
    private int border;
    private int focus;
    private int ripple;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final ExecutorService work = Executors.newSingleThreadExecutor();
    private final ExecutorService thumbnails = Executors.newFixedThreadPool(2);
    private final LruCache<Uri, Bitmap> cache = new LruCache<Uri, Bitmap>(16 * 1024 * 1024) {
        @Override protected int sizeOf(Uri uri, Bitmap bitmap) { return bitmap.getAllocationByteCount(); }
    };
    private final ContentObserver observer = new ContentObserver(main) {
        @Override public void onChange(boolean selfChange) {
            cache.evictAll();
            main.removeCallbacks(refresh);
            main.postDelayed(refresh, 250);
        }
    };
    private final Runnable refresh = this::loadLibrary;
    private final Runnable tick = this::updatePlayback;
    private LinearLayout root;
    private GridView grid;
    private TextView status;
    private TextView count;
    private Button access;
    private RadioButton[] filters;
    private MediaGrid adapter;
    private int filter;
    private int gridPosition;
    private boolean requested;
    private boolean external;
    private Future<?> libraryJob;
    private Future<?> imageJob;
    private Future<?> detailsJob;
    private MediaLibrary.Item current;
    private TextureView video;
    private MediaPlayer videoPlayer;
    private Surface videoSurface;
    private Button play;
    private Button fullscreenButton;
    private ScrollView previewScroll;
    private LinearLayout previewColumn;
    private LinearLayout previewHeader;
    private FrameLayout previewScreen;
    private LinearLayout fileInfo;
    private LinearLayout videoControls;
    private SeekBar seek;
    private TextView position;
    private TextView duration;
    private boolean seeking;
    private boolean prepared;
    private boolean foreground;
    private boolean fullscreen;
    private boolean wantsPlayback;
    private int previousOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED;
    private Size videoBounds = new Size(0, 0);
    private int resumeAt;
    private int pendingSeek = -1;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        background = getColor(R.color.gallery_background);
        panel = getColor(R.color.gallery_panel);
        well = getColor(R.color.gallery_well);
        text = getColor(R.color.gallery_text);
        muted = getColor(R.color.gallery_muted);
        accent = getColor(R.color.gallery_accent);
        onAccent = getColor(R.color.gallery_on_accent);
        border = getColor(R.color.gallery_border);
        focus = getColor(R.color.gallery_focus);
        ripple = getColor(R.color.gallery_ripple);
        requested = getPreferences(MODE_PRIVATE).getBoolean("requested", false);
        root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(background);
        root.setOnApplyWindowInsetsListener((view, packet) -> {
            int types = WindowInsets.Type.displayCutout();
            if (!fullscreen) types |= WindowInsets.Type.systemBars();
            android.graphics.Insets insets = packet.getInsetsIgnoringVisibility(types);
            view.setPadding(insets.left, insets.top, insets.right, insets.bottom);
            return packet;
        });
        setContentView(root);
        getContentResolver().registerContentObserver(MediaLibrary.COLLECTION, true, observer);
        if (state != null) {
            filter = state.getInt("filter");
            gridPosition = state.getInt("grid");
            external = state.getBoolean("external");
            String uri = state.getString("uri");
            if (uri != null) {
                open(new MediaLibrary.Item(Uri.parse(uri), state.getString("name"), state.getString("mime"), state.getLong("duration")), state.getInt("position"));
                videoBounds = new Size(state.getInt("videoWidth"), state.getInt("videoHeight"));
                wantsPlayback = state.getBoolean("playing");
                previousOrientation = state.getInt("previousOrientation", ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED);
                fullscreen = state.getBoolean("fullscreen");
                updateFullscreen();
                return;
            }
        } else if (Intent.ACTION_VIEW.equals(getIntent().getAction())) {
            Uri uri = getIntent().getData();
            String type = getIntent().getType();
            if (uri != null && "content".equals(uri.getScheme()) && type != null &&
                    (type.startsWith("image/") || type.startsWith("video/"))) {
                external = true;
                open(new MediaLibrary.Item(uri, null, type, 0), 0);
                return;
            }
        }
        showLibrary();
    }

    @Override protected void onResume() {
        super.onResume();
        foreground = true;
        loadLibrary();
        syncPlayback();
        updateFullscreen();
    }

    @Override protected void onPause() {
        foreground = false;
        main.removeCallbacks(tick);
        if (prepared) {
            resumeAt = playbackPosition();
            syncPlayback();
        }
        super.onPause();
    }

    @Override protected void onStop() {
        if (!isChangingConfigurations()) wantsPlayback = false;
        super.onStop();
    }

    @Override protected void onSaveInstanceState(Bundle state) {
        state.putInt("filter", filter);
        state.putInt("grid", grid == null ? gridPosition : grid.getFirstVisiblePosition());
        state.putBoolean("external", external);
        if (current != null) {
            state.putString("uri", current.uri.toString());
            state.putString("name", current.name);
            state.putString("mime", current.mime);
            state.putLong("duration", current.duration);
            state.putInt("position", prepared ? playbackPosition() : resumeAt);
            state.putBoolean("fullscreen", fullscreen);
            state.putBoolean("playing", wantsPlayback);
            state.putInt("previousOrientation", previousOrientation);
            state.putInt("videoWidth", videoBounds.getWidth());
            state.putInt("videoHeight", videoBounds.getHeight());
        }
        super.onSaveInstanceState(state);
    }

    @Override protected void onDestroy() {
        getContentResolver().unregisterContentObserver(observer);
        stopPreview();
        work.shutdownNow();
        thumbnails.shutdownNow();
        main.removeCallbacksAndMessages(null);
        super.onDestroy();
    }

    @Override public void onBackPressed() {
        if (fullscreen) setFullscreen(false);
        else if (current == null || external) finish();
        else showLibrary();
    }

    private void showLibrary() {
        stopPreview();
        root.removeAllViews();
        LinearLayout header = line();
        header.setPadding(dp(16), dp(10), dp(16), dp(14));
        ImageView logo = new ImageView(this);
        logo.setImageResource(R.drawable.gallery_icon);
        logo.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        LinearLayout.LayoutParams logoParams = new LinearLayout.LayoutParams(dp(48), dp(48));
        logoParams.setMarginEnd(dp(10));
        header.addView(logo, logoParams);
        TextView title = label("Artemis 相册", 24, text);
        title.setId(R.id.library_title);
        title.setAccessibilityHeading(true);
        title.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        header.addView(title, new LinearLayout.LayoutParams(0, -2, 1));
        access = button("访问权限", () -> {
            if (requested && !hasAnyAccess() && !shouldShowRequestPermissionRationale(Manifest.permission.READ_MEDIA_IMAGES)
                    && !shouldShowRequestPermissionRationale(Manifest.permission.READ_MEDIA_VIDEO)) {
                startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + getPackageName())));
                return;
            }
            requestPermissions(new String[]{Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VIDEO,
                Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED}, MEDIA_PERMISSION);
        });
        access.setId(R.id.media_access);
        LinearLayout.LayoutParams accessParams = new LinearLayout.LayoutParams(-2, -2);
        accessParams.setMarginStart(dp(8));
        header.addView(access, accessParams);
        root.addView(header);

        RadioGroup tabs = new RadioGroup(this);
        tabs.setOrientation(RadioGroup.HORIZONTAL);
        tabs.setBackground(rounded(well, border, 15));
        tabs.setPadding(dp(4), dp(4), dp(4), dp(4));
        String[] names = {"全部", "图片", "视频"};
        int[] ids = {R.id.filter_all, R.id.filter_images, R.id.filter_videos};
        filters = new RadioButton[names.length];
        for (int i = 0; i < names.length; i++) {
            RadioButton tab = new RadioButton(this);
            tab.setId(ids[i]);
            tab.setButtonDrawable(null);
            formatButton(tab, names[i]);
            tab.setGravity(Gravity.CENTER);
            filters[i] = tab;
            RadioGroup.LayoutParams params = new RadioGroup.LayoutParams(0, -2, 1);
            params.setMarginEnd(i == names.length - 1 ? 0 : dp(4));
            tabs.addView(tab, params);
        }
        tabs.check(ids[filter]);
        tabs.setOnCheckedChangeListener((group, id) -> {
            filter = id == R.id.filter_images ? 1 : id == R.id.filter_videos ? 2 : 0;
            gridPosition = 0;
            adapter.replace(new ArrayList<>());
            count.setText("");
            updateFilters();
            loadLibrary();
        });
        LinearLayout.LayoutParams tabParams = new LinearLayout.LayoutParams(-1, -2);
        tabParams.setMargins(dp(16), 0, dp(16), 0);
        root.addView(tabs, tabParams);
        updateFilters();

        LinearLayout groupHeading = line();
        groupHeading.setPadding(dp(16), dp(14), dp(16), dp(7));
        TextView recent = label("最近添加", 15, text);
        recent.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        recent.setAccessibilityHeading(true);
        groupHeading.addView(recent, new LinearLayout.LayoutParams(0, -2, 1));
        count = label("", 13, muted);
        count.setId(R.id.media_count);
        count.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        count.setGravity(Gravity.END | Gravity.CENTER_VERTICAL);
        groupHeading.addView(count);
        root.addView(groupHeading);

        status = label("", 15, muted);
        status.setId(R.id.media_status);
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        status.setGravity(Gravity.CENTER);
        status.setPadding(dp(16), dp(12), dp(16), dp(12));
        root.addView(status);
        grid = new GridView(this);
        grid.setId(R.id.media_grid);
        grid.setPadding(dp(16), dp(3), dp(16), dp(16));
        grid.setClipToPadding(false);
        grid.setNumColumns(GridView.AUTO_FIT);
        grid.setColumnWidth(dp(134));
        grid.setHorizontalSpacing(dp(10));
        grid.setVerticalSpacing(dp(10));
        grid.setStretchMode(GridView.STRETCH_COLUMN_WIDTH);
        adapter = new MediaGrid();
        grid.setAdapter(adapter);
        root.addView(grid, new LinearLayout.LayoutParams(-1, 0, 1));
        loadLibrary();
    }

    private void loadLibrary() {
        if (grid == null || isDestroyed() || !foreground) return;
        if (libraryJob != null) libraryJob.cancel(true);
        boolean pictures = granted(Manifest.permission.READ_MEDIA_IMAGES);
        boolean videos = granted(Manifest.permission.READ_MEDIA_VIDEO);
        boolean selected = granted(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED);
        access.setVisibility(pictures && videos ? View.GONE : View.VISIBLE);
        access.setText(selected ? "调整访问" : "访问权限");
        if (!pictures && !videos && !selected) {
            adapter.replace(new ArrayList<>());
            count.setText("");
            showStatus("授权后可浏览设备上的图片和视频");
            return;
        }
        MediaGrid target = adapter;
        int tab = filter;
        libraryJob = work.submit(() -> {
            try {
                List<MediaLibrary.Item> items = MediaLibrary.list(getContentResolver(), tab != 2 && (pictures || selected), tab != 1 && (videos || selected));
                if (Thread.currentThread().isInterrupted()) return;
                main.post(() -> {
                    if (isDestroyed() || grid == null || adapter != target || tab != filter) return;
                    int index = target.getCount() == 0 ? gridPosition : grid.getFirstVisiblePosition();
                    target.replace(items);
                    grid.setSelection(Math.min(index, Math.max(0, items.size() - 1)));
                    gridPosition = 0;
                    count.setText(items.size() + " 个文件");
                    showStatus(items.isEmpty() ? "没有可显示的媒体" : "");
                });
            } catch (RuntimeException e) {
                main.post(() -> {
                    if (!isDestroyed() && grid != null && target == adapter && tab == filter) {
                        target.replace(new ArrayList<>());
                        count.setText("");
                        showStatus("无法读取媒体库，请检查访问权限");
                    }
                });
            }
        });
    }

    @Override public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] outcomes) {
        super.onRequestPermissionsResult(requestCode, permissions, outcomes);
        if (requestCode == MEDIA_PERMISSION && outcomes.length > 0) {
            requested = true;
            getPreferences(MODE_PRIVATE).edit().putBoolean("requested", true).apply();
            loadLibrary();
        }
    }

    private boolean granted(String permission) { return checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED; }

    private boolean hasAnyAccess() {
        return granted(Manifest.permission.READ_MEDIA_IMAGES) || granted(Manifest.permission.READ_MEDIA_VIDEO)
            || granted(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED);
    }

    private void showStatus(String text) {
        status.setText(text);
        status.setVisibility(text.isEmpty() ? View.GONE : View.VISIBLE);
    }

    private void updateFilters() {
        for (RadioButton tab : filters) {
            tab.setSelected(tab.isChecked());
            styleButton(tab, tab.isChecked(), true);
        }
    }

    private void open(MediaLibrary.Item item, int start) {
        stopPreview();
        if (libraryJob != null) libraryJob.cancel(true);
        grid = null;
        adapter = null;
        current = item;
        resumeAt = start;
        root.removeAllViews();

        previewScroll = new ScrollView(this);
        previewScroll.setFillViewport(true);
        previewColumn = new LinearLayout(this);
        previewColumn.setOrientation(LinearLayout.VERTICAL);
        previewColumn.setPadding(dp(16), 0, dp(16), dp(16));
        previewScroll.addView(previewColumn, new ScrollView.LayoutParams(-1, -2));
        root.addView(previewScroll, new LinearLayout.LayoutParams(-1, 0, 1));

        previewHeader = new LinearLayout(this);
        previewHeader.setOrientation(LinearLayout.VERTICAL);
        previewHeader.setPadding(0, 0, 0, dp(10));
        Button back = button(external ? "返回" : "返回相册", this::onBackPressed);
        back.setId(R.id.preview_back);
        back.setTextColor(accent);
        back.setBackground(buttonSurface(Color.TRANSPARENT, Color.TRANSPARENT, 11, ripple));
        back.setPadding(dp(5), 0, dp(10), 0);
        setButtonIcon(back, R.drawable.gallery_back);
        previewHeader.addView(back, new LinearLayout.LayoutParams(-2, -2));
        TextView title = label(MediaLibrary.name(item), 21, text);
        title.setId(R.id.preview_title);
        title.setAccessibilityHeading(true);
        title.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        previewHeader.addView(title, new LinearLayout.LayoutParams(-1, -2));
        previewColumn.addView(previewHeader);

        previewScreen = new MediaFrame(item.isVideo());
        previewScreen.setClipToOutline(true);
        previewScreen.setBackground(rounded(Color.BLACK, Color.BLACK, 14));
        previewColumn.addView(previewScreen, new LinearLayout.LayoutParams(-1, -2));
        if (item.isVideo()) showVideo(previewScreen, item);
        else showImage(previewScreen, item);

        fileInfo = new LinearLayout(this);
        fileInfo.setOrientation(LinearLayout.VERTICAL);
        fileInfo.setPadding(0, dp(16), 0, 0);
        TextView heading = label("文件信息", 15, text);
        heading.setId(R.id.media_details);
        heading.setAccessibilityHeading(true);
        heading.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        heading.setPadding(0, 0, 0, dp(6));
        fileInfo.addView(heading);
        TextView loading = label("正在读取…", 14, muted);
        fileInfo.addView(loading);
        previewColumn.addView(fileInfo);
        detailsJob = work.submit(() -> {
            MediaLibrary.Details details = MediaLibrary.details(this, item);
            main.post(() -> {
                if (current != item || isDestroyed()) return;
                title.setText(details.name);
                fileInfo.removeView(loading);
                for (MediaLibrary.Field field : details.fields) addDetailRow(field);
                if (item.isVideo() && details.bounds.getWidth() > 0 && details.bounds.getHeight() > 0) {
                    videoBounds = details.bounds;
                    previewScreen.requestLayout();
                    fitVideo();
                    if (fullscreen) updateFullscreen();
                }
            });
        });
    }

    private void addDetailRow(MediaLibrary.Field field) {
        View divider = new View(this);
        divider.setBackgroundColor(border);
        fileInfo.addView(divider, new LinearLayout.LayoutParams(-1, dp(1)));
        LinearLayout row = line();
        row.setPadding(0, dp(8), 0, dp(8));
        row.addView(label(field.label, 14, muted), new LinearLayout.LayoutParams(0, -2, 1));
        TextView value = label(field.value, 14, text);
        value.setGravity(Gravity.END | Gravity.CENTER_VERTICAL);
        value.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        value.setPadding(dp(8), 0, 0, 0);
        row.addView(value, new LinearLayout.LayoutParams(0, -2, 1.25f));
        fileInfo.addView(row);
    }

    private final class MediaFrame extends FrameLayout {
        private final boolean videoFile;

        MediaFrame(boolean videoFile) {
            super(GalleryActivity.this);
            this.videoFile = videoFile;
        }

        @Override protected void onMeasure(int widthSpec, int heightSpec) {
            int height;
            if (fullscreen) {
                // Fill the space assigned by the weighted layout once the viewport has been measured.
                height = View.MeasureSpec.getMode(heightSpec) == View.MeasureSpec.EXACTLY
                    ? View.MeasureSpec.getSize(heightSpec) : 0;
            } else {
                float ratio = videoFile ? 9f / 16 : 2f / 3;
                if (videoFile && videoBounds.getWidth() > 0 && videoBounds.getHeight() > 0) {
                    ratio = Math.max(.48f, Math.min(1.15f, (float) videoBounds.getHeight() / videoBounds.getWidth()));
                }
                height = Math.round(View.MeasureSpec.getSize(widthSpec) * ratio);
            }
            super.onMeasure(widthSpec, View.MeasureSpec.makeMeasureSpec(height, View.MeasureSpec.EXACTLY));
        }
    }

    private void showImage(FrameLayout screen, MediaLibrary.Item item) {
        TextView message = label("正在读取图片…", 14, Color.WHITE);
        message.setGravity(Gravity.CENTER);
        ImageView image = new ImageView(this);
        image.setScaleType(ImageView.ScaleType.FIT_CENTER);
        screen.addView(image, new FrameLayout.LayoutParams(-1, -1));
        screen.addView(message, new FrameLayout.LayoutParams(-1, -1));
        enableZoom(image);
        imageJob = work.submit(() -> {
            try {
                Bitmap bitmap = ImageDecoder.decodeBitmap(ImageDecoder.createSource(getContentResolver(), item.uri), (decoder, info, src) -> {
                    int width = info.getSize().getWidth();
                    int height = info.getSize().getHeight();
                    double scale = Math.min(1.0, Math.min(4096.0 / Math.max(width, height), Math.sqrt(8_000_000.0 / ((double) width * height))));
                    if (scale < 1.0) decoder.setTargetSize(Math.max(1, (int) (width * scale)), Math.max(1, (int) (height * scale)));
                });
                main.post(() -> {
                    if (current == item && !isDestroyed()) {
                        image.setImageBitmap(bitmap);
                        message.setVisibility(View.GONE);
                    }
                });
            } catch (IOException | RuntimeException e) {
                main.post(() -> { if (current == item && !isDestroyed()) message.setText("无法打开这张图片"); });
            }
        });
    }

    private void enableZoom(ImageView image) {
        ScaleGestureDetector scale = new ScaleGestureDetector(this, new ScaleGestureDetector.SimpleOnScaleGestureListener() {
            @Override public boolean onScale(ScaleGestureDetector event) {
                zoom(image, image.getScaleX() * event.getScaleFactor());
                return true;
            }
        });
        GestureDetector gestures = new GestureDetector(this, new GestureDetector.SimpleOnGestureListener() {
            @Override public boolean onDown(MotionEvent event) { return true; }
            @Override public boolean onDoubleTap(MotionEvent event) {
                zoom(image, image.getScaleX() > 1 ? 1 : 2);
                return true;
            }
            @Override public boolean onScroll(MotionEvent from, MotionEvent to, float dx, float dy) {
                if (scale.isInProgress() || image.getScaleX() <= 1) return false;
                pan(image, image.getTranslationX() - dx, image.getTranslationY() - dy);
                return true;
            }
        });
        image.setOnTouchListener((view, event) -> {
            if (event.getPointerCount() > 1 || image.getScaleX() > 1) {
                view.getParent().requestDisallowInterceptTouchEvent(true);
            }
            scale.onTouchEvent(event);
            gestures.onTouchEvent(event);
            return true;
        });
    }

    private static void zoom(ImageView image, float value) {
        float scale = Math.max(1, Math.min(4, value));
        image.setScaleX(scale);
        image.setScaleY(scale);
        pan(image, image.getTranslationX(), image.getTranslationY());
    }

    private static void pan(ImageView image, float x, float y) {
        float growth = (image.getScaleX() - 1) / 2;
        float maxX = image.getWidth() * growth;
        float maxY = image.getHeight() * growth;
        image.setTranslationX(Math.max(-maxX, Math.min(maxX, x)));
        image.setTranslationY(Math.max(-maxY, Math.min(maxY, y)));
    }

    private void showVideo(FrameLayout screen, MediaLibrary.Item item) {
        TextureView picture = new TextureView(this);
        picture.setId(R.id.video_surface);
        picture.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        video = picture;
        screen.addView(picture, new FrameLayout.LayoutParams(-1, -1));
        ImageView poster = new ImageView(this);
        poster.setScaleType(ImageView.ScaleType.FIT_CENTER);
        poster.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        poster.setImageBitmap(cache.get(item.uri));
        screen.addView(poster, new FrameLayout.LayoutParams(-1, -1));
        TextView message = label("正在打开视频…", 14, Color.WHITE);
        message.setGravity(Gravity.CENTER);
        screen.addView(message, new FrameLayout.LayoutParams(-1, -1));
        LinearLayout bar = new LinearLayout(this);
        videoControls = bar;
        bar.setOrientation(LinearLayout.VERTICAL);
        play = button("播放", () -> {
            wantsPlayback = !wantsPlayback;
            syncPlayback();
            setControlsVisible(true);
        });
        play.setId(R.id.play_pause);
        styleButton(play, true, false);
        setButtonIcon(play, R.drawable.gallery_play);
        play.setEnabled(false);
        seek = new SeekBar(this);
        seek.setId(R.id.playback_seek);
        seek.setEnabled(false);
        seek.setContentDescription("播放进度");
        seek.setProgressTintList(ColorStateList.valueOf(accent));
        seek.setProgressBackgroundTintList(ColorStateList.valueOf(border));
        seek.setThumbTintList(ColorStateList.valueOf(accent));
        LinearLayout timeline = line();
        position = label("00:00", 13, muted);
        position.setId(R.id.playback_time);
        position.setSingleLine(true);
        timeline.addView(position);
        timeline.addView(seek, new LinearLayout.LayoutParams(0, dp(48), 1));
        duration = label(MediaLibrary.time(item.duration), 13, muted);
        duration.setId(R.id.playback_duration);
        duration.setSingleLine(true);
        timeline.addView(duration);
        bar.addView(timeline);
        LinearLayout actions = line();
        actions.addView(play);
        actions.addView(new View(this), new LinearLayout.LayoutParams(0, 1, 1));
        fullscreenButton = button("全屏", () -> setFullscreen(!fullscreen));
        fullscreenButton.setId(R.id.video_fullscreen);
        setButtonIcon(fullscreenButton, R.drawable.gallery_expand);
        actions.addView(fullscreenButton);
        bar.addView(actions);
        previewColumn.addView(bar);
        picture.setOnClickListener(view -> {
            if (fullscreen) setControlsVisible(videoControls.getVisibility() != View.VISIBLE);
        });
        seek.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            @Override public void onStartTrackingTouch(SeekBar bar) {
                seeking = true;
            }
            @Override public void onProgressChanged(SeekBar bar, int progress, boolean fromUser) {
                if (fromUser) {
                    position.setText(MediaLibrary.time(progress));
                    if (!seeking) seekVideo(progress);
                }
            }
            @Override public void onStopTrackingTouch(SeekBar bar) {
                seekVideo(bar.getProgress());
                seeking = false;
                setControlsVisible(true);
            }
        });
        MediaPlayer player = new MediaPlayer();
        videoPlayer = player;
        imageJob = thumbnails.submit(() -> {
            try {
                Bitmap frame = getContentResolver().loadThumbnail(item.uri, new Size(720, 720), null);
                main.post(() -> {
                    if (current == item && !isDestroyed() && poster.getVisibility() == View.VISIBLE) {
                        poster.setImageBitmap(frame);
                    }
                });
            } catch (IOException | RuntimeException ignored) { }
        });
        player.setOnInfoListener((media, info, extra) -> {
            if (videoPlayer != media || info != MediaPlayer.MEDIA_INFO_VIDEO_RENDERING_START) return false;
            poster.setVisibility(View.GONE);
            poster.setImageDrawable(null);
            return true;
        });
        player.setAudioAttributes(new AudioAttributes.Builder()
            .setUsage(AudioAttributes.USAGE_MEDIA).setContentType(AudioAttributes.CONTENT_TYPE_MOVIE).build());
        picture.setSurfaceTextureListener(new TextureView.SurfaceTextureListener() {
            @Override public void onSurfaceTextureAvailable(SurfaceTexture texture, int width, int height) {
                if (video != picture || videoPlayer == null) return;
                setVideoSurface(new Surface(texture));
                fitVideo();
                syncPlayback();
            }

            @Override public void onSurfaceTextureSizeChanged(SurfaceTexture texture, int width, int height) {
                if (video == picture) fitVideo();
            }

            @Override public boolean onSurfaceTextureDestroyed(SurfaceTexture texture) {
                if (video == picture) {
                    setVideoSurface(null);
                    syncPlayback();
                }
                return true;
            }

            @Override public void onSurfaceTextureUpdated(SurfaceTexture texture) {}
        });
        if (picture.isAvailable()) setVideoSurface(new Surface(picture.getSurfaceTexture()));
        player.setOnPreparedListener(media -> {
            if (videoPlayer != media) return;
            prepared = true;
            seek.setMax(Math.max(0, player.getDuration()));
            duration.setText(MediaLibrary.time(player.getDuration()));
            seek.setEnabled(player.getDuration() > 0);
            play.setEnabled(true);
            message.setVisibility(View.GONE);
            if (videoBounds.getWidth() == 0 && media.getVideoWidth() > 0 && media.getVideoHeight() > 0) {
                videoBounds = new Size(media.getVideoWidth(), media.getVideoHeight());
                previewScreen.requestLayout();
                if (fullscreen) updateFullscreen();
            }
            fitVideo();
            if (resumeAt > 0) seekVideo(resumeAt);
            syncPlayback();
            setControlsVisible(true);
        });
        player.setOnSeekCompleteListener(media -> {
            if (videoPlayer != media) return;
            pendingSeek = -1;
            updatePlayback();
        });
        player.setOnCompletionListener(media -> {
            if (videoPlayer != media) return;
            wantsPlayback = false;
            updatePlayback();
            setControlsVisible(true);
        });
        player.setOnErrorListener((media, error, extra) -> {
            if (videoPlayer == media) {
                poster.setVisibility(View.GONE);
                showVideoError(message);
            }
            return true;
        });
        try {
            player.setDataSource(this, item.uri);
            player.prepareAsync();
        } catch (IOException | RuntimeException error) {
            poster.setVisibility(View.GONE);
            showVideoError(message);
        }
    }

    private void fitVideo() {
        if (video == null || video.getWidth() == 0 || video.getHeight() == 0
                || videoBounds.getWidth() == 0 || videoBounds.getHeight() == 0) return;
        float viewAspect = (float) video.getWidth() / video.getHeight();
        float videoAspect = (float) videoBounds.getWidth() / videoBounds.getHeight();
        Matrix transform = new Matrix();
        transform.setScale(Math.min(1f, videoAspect / viewAspect), Math.min(1f, viewAspect / videoAspect),
            video.getWidth() / 2f, video.getHeight() / 2f);
        video.setTransform(transform);
    }

    private void setVideoSurface(Surface surface) {
        if (videoPlayer != null) videoPlayer.setSurface(surface);
        if (videoSurface != null) videoSurface.release();
        videoSurface = surface;
    }

    private void syncPlayback() {
        if (!prepared) return;
        boolean playing = videoPlayer.isPlaying();
        boolean shouldPlay = foreground && videoSurface != null && wantsPlayback;
        if (shouldPlay && !playing) videoPlayer.start();
        if (!shouldPlay && playing) videoPlayer.pause();
        updatePlayback();
    }

    private void releaseVideoPlayer() {
        prepared = false;
        pendingSeek = -1;
        if (videoPlayer != null) {
            MediaPlayer player = videoPlayer;
            videoPlayer = null;
            player.release();
        }
        setVideoSurface(null);
    }

    private void showVideoError(TextView message) {
        releaseVideoPlayer();
        wantsPlayback = false;
        setControlsVisible(true);
        play.setEnabled(false);
        seek.setEnabled(false);
        message.setText("无法播放这个视频");
        message.setVisibility(View.VISIBLE);
    }

    private void setFullscreen(boolean enabled) {
        if (enabled) previousOrientation = getRequestedOrientation();
        fullscreen = enabled;
        updateFullscreen();
        if (!enabled && getRequestedOrientation() != previousOrientation) setRequestedOrientation(previousOrientation);
    }

    private void updateFullscreen() {
        WindowInsetsController controller = getWindow().getInsetsController();
        if (controller != null) {
            controller.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
            if (fullscreen) controller.hide(WindowInsets.Type.systemBars());
            else controller.show(WindowInsets.Type.systemBars());
        }
        root.requestApplyInsets();
        if (fullscreenButton == null) return;
        fullscreenButton.setText(fullscreen ? "退出全屏" : "全屏");
        setButtonIcon(fullscreenButton, fullscreen ? R.drawable.gallery_collapse : R.drawable.gallery_expand);
        LinearLayout.LayoutParams screenParams = (LinearLayout.LayoutParams) previewScreen.getLayoutParams();
        if (fullscreen != (screenParams.weight > 0)) {
            previewColumn.setPadding(fullscreen ? 0 : dp(16), 0, fullscreen ? 0 : dp(16), fullscreen ? 0 : dp(16));
            previewHeader.setOrientation(fullscreen ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
            previewHeader.setGravity(Gravity.CENTER_VERTICAL);
            previewHeader.setPadding(fullscreen ? dp(12) : 0, 0, fullscreen ? dp(12) : 0, fullscreen ? 0 : dp(10));
            TextView title = previewHeader.findViewById(R.id.preview_title);
            title.setTextSize(fullscreen ? 17 : 21);
            title.setMaxLines(fullscreen ? 1 : Integer.MAX_VALUE);
            title.setEllipsize(fullscreen ? TextUtils.TruncateAt.END : null);
            title.setLayoutParams(fullscreen ? new LinearLayout.LayoutParams(0, -2, 1) : new LinearLayout.LayoutParams(-1, -2));
            previewScreen.setBackground(rounded(Color.BLACK, Color.BLACK, fullscreen ? 0 : 14));
            previewScreen.setLayoutParams(fullscreen ? new LinearLayout.LayoutParams(-1, 0, 1) : new LinearLayout.LayoutParams(-1, -2));
            videoControls.setPadding(fullscreen ? dp(12) : 0, 0, fullscreen ? dp(12) : 0, fullscreen ? dp(8) : 0);
            fileInfo.setVisibility(fullscreen ? View.GONE : View.VISIBLE);
            if (fullscreen) previewScroll.smoothScrollTo(0, 0);
        }
        setControlsVisible(true);
        if (fullscreen && videoBounds.getWidth() > 0 && videoBounds.getHeight() > 0) {
            int orientation = videoBounds.getWidth() > videoBounds.getHeight()
                ? ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE : ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT;
            if (getRequestedOrientation() != orientation) setRequestedOrientation(orientation);
        }
    }

    private void setControlsVisible(boolean visible) {
        if (videoControls == null) return;
        if (!visible && (!fullscreen || seeking)) return;
        videoControls.setVisibility(visible ? View.VISIBLE : View.GONE);
        previewHeader.setVisibility(visible ? View.VISIBLE : View.GONE);
        video.setImportantForAccessibility(fullscreen ? View.IMPORTANT_FOR_ACCESSIBILITY_YES : View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        video.setContentDescription(!fullscreen ? null : visible ? "隐藏播放控件" : "显示播放控件");
    }

    private void updatePlayback() {
        main.removeCallbacks(tick);
        if (!prepared || !foreground) return;
        boolean playing = videoPlayer.isPlaying();
        String action = playing ? "暂停" : "播放";
        if (!action.contentEquals(play.getText())) {
            play.setText(action);
            setButtonIcon(play, playing ? R.drawable.gallery_pause : R.drawable.gallery_play);
        }
        if (!seeking) {
            int now = playbackPosition();
            seek.setProgress(now);
            String elapsed = MediaLibrary.time(now);
            if (!elapsed.contentEquals(position.getText())) position.setText(elapsed);
        }
        if (playing) main.postDelayed(tick, 250);
    }

    private int playbackPosition() {
        return pendingSeek >= 0 ? pendingSeek : videoPlayer.getCurrentPosition();
    }

    private void seekVideo(int milliseconds) {
        if (!prepared || videoPlayer == null) return;
        pendingSeek = milliseconds;
        videoPlayer.seekTo(milliseconds, MediaPlayer.SEEK_CLOSEST);
    }

    private void stopPreview() {
        current = null;
        main.removeCallbacks(tick);
        if (imageJob != null) imageJob.cancel(true);
        if (detailsJob != null) detailsJob.cancel(true);
        video = null;
        releaseVideoPlayer();
        seeking = false;
        wantsPlayback = false;
        videoBounds = new Size(0, 0);
        fullscreenButton = null;
        videoControls = null;
        previewHeader = null;
        previewScreen = null;
        previewScroll = null;
        previewColumn = null;
        fileInfo = null;
    }

    private int dp(int value) { return Math.round(value * getResources().getDisplayMetrics().density); }

    private LinearLayout line() {
        LinearLayout line = new LinearLayout(this);
        line.setGravity(Gravity.CENTER_VERTICAL);
        return line;
    }

    private TextView label(String value, int size, int color) {
        TextView view = new TextView(this);
        view.setText(value);
        view.setTextSize(size);
        view.setTextColor(color);
        view.setGravity(Gravity.CENTER_VERTICAL);
        return view;
    }

    private Button button(String caption, Runnable action) {
        Button button = new Button(this);
        formatButton(button, caption);
        styleButton(button, false, false);
        button.setOnClickListener(view -> action.run());
        return button;
    }

    private void formatButton(Button button, String caption) {
        button.setAllCaps(false);
        button.setMinWidth(dp(48));
        button.setMinimumWidth(dp(48));
        button.setMinHeight(dp(48));
        button.setMinimumHeight(dp(48));
        button.setBackgroundTintList(null);
        button.setStateListAnimator(null);
        button.setPadding(dp(12), 0, dp(12), 0);
        button.setText(caption);
        button.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        button.setTextSize(14);
    }

    private GradientDrawable rounded(int fill, int border, int radius) {
        GradientDrawable drawable = new GradientDrawable();
        drawable.setColor(fill);
        drawable.setCornerRadius(dp(radius));
        drawable.setStroke(dp(1), border);
        return drawable;
    }

    private void setButtonIcon(Button button, int drawableId) {
        Drawable icon = getDrawable(drawableId).mutate();
        icon.setTintList(button.getTextColors());
        button.setCompoundDrawablePadding(dp(6));
        button.setCompoundDrawablesRelativeWithIntrinsicBounds(icon, null, null, null);
    }

    private void styleButton(Button button, boolean selected, boolean tab) {
        int[][] states = {{-android.R.attr.state_enabled}, {}};
        int foreground = selected ? onAccent : tab ? muted : text;
        button.setTextColor(new ColorStateList(states, new int[]{selected ? onAccent : muted, foreground}));
        int fill = selected ? accent : tab ? Color.TRANSPARENT : panel;
        button.setBackground(buttonSurface(fill, tab || selected ? Color.TRANSPARENT : border, 11,
            selected ? (onAccent & 0x00FFFFFF) | 0x26000000 : ripple));
    }

    private RippleDrawable buttonSurface(int fill, int outline, int radius, int pressColor) {
        GradientDrawable focused = rounded(fill, focus, radius);
        focused.setStroke(dp(2), focus);
        StateListDrawable states = new StateListDrawable();
        states.addState(new int[]{android.R.attr.state_focused}, focused);
        states.addState(new int[0], rounded(fill, outline, radius));
        return new RippleDrawable(ColorStateList.valueOf(pressColor), states, rounded(Color.WHITE, Color.WHITE, radius));
    }

    private final class MediaGrid extends BaseAdapter {
        private List<MediaLibrary.Item> items = new ArrayList<>();

        void replace(List<MediaLibrary.Item> next) { items = next; notifyDataSetChanged(); }
        @Override public int getCount() { return items.size(); }
        @Override public MediaLibrary.Item getItem(int index) { return items.get(index); }
        @Override public long getItemId(int index) { return index; }

        @Override public View getView(int index, View old, ViewGroup parent) {
            Tile tile = old instanceof Tile ? (Tile) old : new Tile();
            tile.bind(getItem(index));
            return tile;
        }
    }

    private final class Tile extends FrameLayout {
        private final FrameLayout photo;
        private final ImageView picture;
        private final Button action;
        private final TextView filename;
        private final TextView size;
        private final TextView badge;
        private MediaLibrary.Item item;
        private Future<?> request;

        Tile() {
            super(GalleryActivity.this);
            setBackground(rounded(panel, border, 14));
            setClipToOutline(true);
            setLayoutParams(new GridView.LayoutParams(-1, -2));
            setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);

            LinearLayout content = new LinearLayout(GalleryActivity.this);
            content.setOrientation(LinearLayout.VERTICAL);
            content.setPadding(dp(1), dp(1), dp(1), dp(1));
            content.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS);
            addView(content, new FrameLayout.LayoutParams(-1, -2));
            photo = new FrameLayout(GalleryActivity.this);
            photo.setBackgroundColor(well);
            content.addView(photo, new LinearLayout.LayoutParams(-1, dp(90)));
            picture = new ImageView(GalleryActivity.this);
            picture.setScaleType(ImageView.ScaleType.CENTER_CROP);
            photo.addView(picture, new FrameLayout.LayoutParams(-1, -1));
            badge = label("", 12, Color.WHITE);
            badge.setBackground(rounded(0xED101A17, Color.TRANSPARENT, 6));
            badge.setPadding(dp(6), dp(2), dp(6), dp(2));
            FrameLayout.LayoutParams badgeParams = new FrameLayout.LayoutParams(-2, -2, Gravity.BOTTOM | Gravity.END);
            badgeParams.setMarginEnd(dp(7));
            badgeParams.bottomMargin = dp(7);
            photo.addView(badge, badgeParams);

            LinearLayout caption = new LinearLayout(GalleryActivity.this);
            caption.setOrientation(LinearLayout.VERTICAL);
            caption.setPadding(dp(10), dp(7), dp(10), dp(8));
            filename = label("", 14, text);
            filename.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
            filename.setSingleLine(true);
            filename.setEllipsize(TextUtils.TruncateAt.END);
            caption.addView(filename);
            size = label("", 12, muted);
            caption.addView(size);
            content.addView(caption, new LinearLayout.LayoutParams(-1, -2));

            // The native button spans the entire tile and announces both caption lines.
            action = button("", () -> {
                if (item == null || grid == null) return;
                gridPosition = grid.getFirstVisiblePosition();
                open(item, 0);
            });
            action.setId(R.id.media_item);
            action.setSingleLine(true);
            action.setTextColor(Color.TRANSPARENT);
            action.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_YES);
            action.setBackground(buttonSurface(Color.TRANSPARENT, Color.TRANSPARENT, 14, ripple));
            addView(action, new FrameLayout.LayoutParams(-1, -1));
        }

        @Override protected void onMeasure(int widthSpec, int heightSpec) {
            int width = View.MeasureSpec.getSize(widthSpec);
            photo.getLayoutParams().height = Math.max(dp(76), (width - dp(2)) * 2 / 3);
            super.onMeasure(widthSpec, heightSpec);
        }

        void bind(MediaLibrary.Item media) {
            if (request != null) request.cancel(true);
            item = media;
            String name = MediaLibrary.name(media);
            String resolution = media.resolution();
            filename.setText(name);
            size.setText(resolution);
            action.setText(name);
            String kind = media.isVideo() ? "视频" : "图片";
            String duration = media.isVideo() && media.duration > 0 ? "，时长 " + MediaLibrary.time(media.duration) : "";
            action.setContentDescription(name + "，" + kind + "，分辨率 " + resolution + duration);
            badge.setText(media.duration > 0 ? "▶ " + MediaLibrary.time(media.duration) : "▶ 视频");
            badge.setVisibility(media.isVideo() ? VISIBLE : GONE);
            Bitmap cached = cache.get(media.uri);
            picture.setImageBitmap(cached);
            if (cached != null) return;
            request = thumbnails.submit(() -> {
                try {
                    if (Thread.currentThread().isInterrupted()) return;
                    Bitmap bitmap = getContentResolver().loadThumbnail(media.uri, new Size(256, 256), null);
                    if (Thread.currentThread().isInterrupted()) return;
                    cache.put(media.uri, bitmap);
                    main.post(() -> { if (item == media && !isDestroyed()) picture.setImageBitmap(bitmap); });
                } catch (IOException | RuntimeException ignored) { }
            });
        }
    }
}
