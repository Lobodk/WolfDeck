package com.wolfdeck.transport;

import com.google.zxing.BinaryBitmap;
import com.google.zxing.DecodeHintType;
import com.google.zxing.PlanarYUVLuminanceSource;
import com.google.zxing.ReaderException;
import com.google.zxing.common.HybridBinarizer;
import com.google.zxing.common.GlobalHistogramBinarizer;
import com.google.zxing.qrcode.QRCodeReader;
import java.nio.ByteBuffer;
import java.util.Collections;

public final class QrFrame {
    private QrFrame() {}

    public static String decode(ByteBuffer plane, int rowStride, int pixelStride,
                                int left, int top, int width, int height, int rotation) {
        return decode(copy(plane, rowStride, pixelStride, left, top, width, height, rotation, 1));
    }

    public record Luma(byte[] pixels, int width, int height) {}

    public static Luma copy(ByteBuffer plane, int rowStride, int pixelStride,
                            int left, int top, int width, int height, int rotation, int step) {
        int base = plane.position();
        if (width <= 0 || height <= 0 || (long) width * height > 4_000_000 ||
                left < 0 || top < 0 || rowStride <= 0 || pixelStride <= 0 || step < 1 ||
                ((long) left + width - 1) * pixelStride >= rowStride ||
                base + ((long) top + height - 1) * rowStride + ((long) left + width - 1) * pixelStride >= plane.limit() ||
                (rotation != 0 && rotation != 90 && rotation != 180 && rotation != 270)) return null;
        int cols = (width - 1) / step + 1, rows = (height - 1) / step + 1;
        int w = rotation % 180 == 0 ? cols : rows;
        int h = rotation % 180 == 0 ? rows : cols;
        byte[] luminance = new byte[w * h];
        ByteBuffer contiguous = rotation == 0 && step == 1 && pixelStride == 1 ? plane.duplicate() : null;
        for (int y = 0; y < rows; y++) {
            int row = base + (top + y * step) * rowStride + left * pixelStride;
            if (contiguous != null) {
                contiguous.position(row);
                contiguous.get(luminance, y * cols, cols);
                continue;
            }
            for (int x = 0; x < cols; x++) {
                int target;
                switch (rotation) {
                    case 90: target = x * w + rows - 1 - y; break;
                    case 180: target = (rows - 1 - y) * w + cols - 1 - x; break;
                    case 270: target = (cols - 1 - x) * w + y; break;
                    default: target = y * w + x;
                }
                luminance[target] = plane.get(row + x * step * pixelStride);
            }
        }
        return new Luma(luminance, w, h);
    }

    public static String decode(Luma frame) {
        return decode(frame, true);
    }

    public static String decode(Luma frame, boolean enhance) {
        if (frame == null) return null;
        String text = read(frame);
        if (text != null || !enhance) return text;
        // Give the detector finer sampling around the guide when a distant QR
        // occupies only a few sensor pixels per module. The first pass stays full-frame.
        int width = Math.min(800, frame.width());
        int height = Math.min(800, frame.height());
        int left = (frame.width() - width) / 2;
        int top = (frame.height() - height) / 2;
        byte[] scaled = new byte[width * height * 4];
        for (int y = 0; y < height * 2; y++) {
            int row = (top + y / 2) * frame.width();
            int next = row + (y % 2 == 1 && y / 2 + 1 < height ? frame.width() : 0);
            for (int x = 0; x < width * 2; x++) {
                int col = left + x / 2;
                int right = col + (x % 2 == 1 && x / 2 + 1 < width ? 1 : 0);
                scaled[y * width * 2 + x] = (byte)(((frame.pixels()[row + col] & 255) +
                        (frame.pixels()[row + right] & 255) + (frame.pixels()[next + col] & 255) +
                        (frame.pixels()[next + right] & 255) + 2) / 4);
            }
        }
        return read(new Luma(scaled, width * 2, height * 2));
    }

    private static String read(Luma frame) {
        var source = new PlanarYUVLuminanceSource(frame.pixels(), frame.width(), frame.height(),
                0, 0, frame.width(), frame.height(), false);
        var hints = Collections.singletonMap(DecodeHintType.TRY_HARDER, Boolean.TRUE);
        try {
            return new QRCodeReader().decode(new BinaryBitmap(new HybridBinarizer(source)), hints).getText();
        } catch (ReaderException ignored) {
            try { return new QRCodeReader().decode(new BinaryBitmap(new GlobalHistogramBinarizer(source)), hints).getText(); }
            catch (ReaderException alsoIgnored) { return null; }
        }
    }

}
