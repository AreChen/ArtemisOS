package com.artemisos.gallery;

import android.content.ContentResolver;
import android.content.ContentUris;
import android.content.Context;
import android.database.Cursor;
import android.graphics.BitmapFactory;
import android.media.MediaExtractor;
import android.media.MediaFormat;
import android.media.MediaMetadataRetriever;
import android.net.Uri;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.text.format.DateUtils;
import android.text.format.Formatter;
import android.util.Size;

import java.io.IOException;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

final class MediaLibrary {
    static final Uri COLLECTION = MediaStore.Files.getContentUri(MediaStore.VOLUME_EXTERNAL);

    static final class Item {
        final Uri uri;
        final String name;
        final String mime;
        final long duration;
        final int width;
        final int height;

        Item(Uri uri, String name, String mime, long duration) {
            this(uri, name, mime, duration, 0, 0);
        }

        Item(Uri uri, String name, String mime, long duration, int width, int height) {
            this.uri = uri;
            this.name = name;
            this.mime = mime;
            this.duration = duration;
            this.width = width;
            this.height = height;
        }

        boolean isVideo() { return mime.startsWith("video/"); }
        String resolution() { return MediaLibrary.resolution(width, height); }
    }

    static final class Field {
        final String label;
        final String value;

        Field(String label, String value) {
            this.label = label;
            this.value = value;
        }
    }

    static final class Details {
        final String name;
        final Size bounds;
        final List<Field> fields;

        Details(String name, Size bounds, List<Field> fields) {
            this.name = name;
            this.bounds = bounds;
            this.fields = fields;
        }
    }

    static List<Item> list(ContentResolver resolver, boolean images, boolean videos) {
        List<Item> result = new ArrayList<>();
        if (!images && !videos) return result;
        String mediaType = MediaStore.Files.FileColumns.MEDIA_TYPE;
        String image = Integer.toString(MediaStore.Files.FileColumns.MEDIA_TYPE_IMAGE);
        String video = Integer.toString(MediaStore.Files.FileColumns.MEDIA_TYPE_VIDEO);
        String selection = mediaType + (images && videos ? " IN (?, ?)" : " = ?");
        String[] args = images && videos ? new String[]{image, video} : new String[]{images ? image : video};
        String[] columns = {MediaStore.MediaColumns._ID, MediaStore.MediaColumns.VOLUME_NAME,
            MediaStore.MediaColumns.DISPLAY_NAME, MediaStore.MediaColumns.MIME_TYPE,
            MediaStore.MediaColumns.DURATION, mediaType, MediaStore.MediaColumns.WIDTH,
            MediaStore.MediaColumns.HEIGHT};
        try (Cursor cursor = resolver.query(COLLECTION, columns, selection, args,
                MediaStore.MediaColumns.DATE_ADDED + " DESC, " + MediaStore.MediaColumns._ID + " DESC")) {
            while (cursor != null && cursor.moveToNext()) {
                boolean isVideo = cursor.getInt(5) == MediaStore.Files.FileColumns.MEDIA_TYPE_VIDEO;
                Uri collection = isVideo ? MediaStore.Video.Media.getContentUri(cursor.getString(1))
                    : MediaStore.Images.Media.getContentUri(cursor.getString(1));
                String mime = cursor.getString(3);
                result.add(new Item(ContentUris.withAppendedId(collection, cursor.getLong(0)),
                    cursor.getString(2), mime == null ? (isVideo ? "video/*" : "image/*") : mime,
                    cursor.getLong(4), cursor.getInt(6), cursor.getInt(7)));
            }
        }
        return result;
    }

    static String name(Item item) {
        return item.name == null || item.name.isEmpty() ? (item.isVideo() ? "视频" : "图片") : item.name;
    }

    static String time(long duration) {
        return DateUtils.formatElapsedTime(Math.max(0, duration) / 1000);
    }

    static Size videoSize(MediaMetadataRetriever media) {
        int width = (int) number(media.extractMetadata(MediaMetadataRetriever.METADATA_KEY_VIDEO_WIDTH));
        int height = (int) number(media.extractMetadata(MediaMetadataRetriever.METADATA_KEY_VIDEO_HEIGHT));
        long rotation = number(media.extractMetadata(MediaMetadataRetriever.METADATA_KEY_VIDEO_ROTATION));
        return rotation == 90 || rotation == 270 ? new Size(height, width) : new Size(width, height);
    }

    static Details details(Context context, Item item) {
        ContentResolver resolver = context.getContentResolver();
        String name = name(item);
        long size = -1;
        try (Cursor cursor = resolver.query(item.uri,
                new String[]{OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE}, null, null, null)) {
            if (cursor != null && cursor.moveToFirst()) {
                if (!cursor.isNull(0)) name = cursor.getString(0);
                if (!cursor.isNull(1)) size = cursor.getLong(1);
            }
        } catch (RuntimeException ignored) {
            // Some file providers expose a stream without OpenableColumns.
        }

        List<Field> fields = new ArrayList<>();
        Size bounds = new Size(item.width, item.height);
        if (item.isVideo()) {
            long duration = item.duration;
            long bitrate = 0;
            try (MediaMetadataRetriever media = new MediaMetadataRetriever()) {
                media.setDataSource(context, item.uri);
                Size reported = videoSize(media);
                if (reported.getWidth() > 0 && reported.getHeight() > 0) bounds = reported;
                duration = Math.max(duration, number(media.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)));
                bitrate = number(media.extractMetadata(MediaMetadataRetriever.METADATA_KEY_BITRATE));
            } catch (IOException | RuntimeException ignored) { }
            fields.add(new Field("分辨率", resolution(bounds.getWidth(), bounds.getHeight())));
            long trackBitrate = videoTrackBitrate(context, item.uri);
            if (trackBitrate > 0) fields.add(new Field("视频轨码率", formatBitrate(trackBitrate)));
            if (bitrate > 0) fields.add(new Field("平均总码率", formatBitrate(bitrate)));
            else if (size > 0 && duration > 0) fields.add(new Field("平均总码率（估算）", formatBitrate(size * 8000.0 / duration)));
            else fields.add(new Field("平均总码率", "未知"));
            fields.add(new Field("时长", duration > 0 ? time(duration) : "未知"));
        } else {
            BitmapFactory.Options image = new BitmapFactory.Options();
            image.inJustDecodeBounds = true;
            try (InputStream input = resolver.openInputStream(item.uri)) {
                BitmapFactory.decodeStream(input, null, image);
            } catch (IOException | RuntimeException ignored) { }
            if (image.outWidth > 0 && image.outHeight > 0) bounds = new Size(image.outWidth, image.outHeight);
            fields.add(new Field("原始分辨率", resolution(bounds.getWidth(), bounds.getHeight())));
        }
        fields.add(new Field("文件大小", size >= 0 ? Formatter.formatShortFileSize(context, size) : "未知"));
        fields.add(new Field("格式", item.mime));
        return new Details(name, bounds, fields);
    }

    private static long videoTrackBitrate(Context context, Uri uri) {
        MediaExtractor extractor = new MediaExtractor();
        try {
            extractor.setDataSource(context, uri, null);
            for (int i = 0; i < extractor.getTrackCount(); i++) {
                MediaFormat format = extractor.getTrackFormat(i);
                String mime = format.getString(MediaFormat.KEY_MIME);
                if (mime != null && mime.startsWith("video/")) {
                    return format.getInteger(MediaFormat.KEY_BIT_RATE, 0);
                }
            }
        } catch (IOException | RuntimeException ignored) { }
        finally { extractor.release(); }
        return 0;
    }

    private static long number(String value) {
        try { return Long.parseLong(value); }
        catch (NumberFormatException e) { return 0; }
    }

    private static String resolution(long width, long height) {
        return width > 0 && height > 0 ? width + " × " + height : "未知";
    }

    private static String formatBitrate(double bitrate) {
        if (bitrate >= 1_000_000) return String.format(Locale.getDefault(), "%.2f Mbps", bitrate / 1_000_000);
        if (bitrate >= 1_000) return String.format(Locale.getDefault(), "%.1f kbps", bitrate / 1_000);
        return String.format(Locale.getDefault(), "%.0f bps", bitrate);
    }

}
