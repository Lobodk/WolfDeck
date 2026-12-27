import com.google.zxing.BarcodeFormat;
import com.google.zxing.EncodeHintType;
import com.google.zxing.qrcode.QRCodeWriter;
import com.wolfdeck.transport.PairingInvitation;
import com.wolfdeck.transport.QrFrame;
import java.awt.image.BufferedImage;
import java.nio.ByteBuffer;
import java.nio.file.Path;
import java.util.Map;
import javax.imageio.ImageIO;

public class ScannerDecodeCheck {
    public static void main(String[] args) throws Exception {
        BufferedImage qr = ImageIO.read(Path.of(args[0]).toFile());
        String text = PairingInvitation.decodeImage(qr.getWidth(), qr.getHeight(),
                qr.getRGB(0, 0, qr.getWidth(), qr.getHeight(), null, 0, qr.getWidth()));
        for (int dpi : new int[] {100, 125, 150, 175, 200}) {
            int modules = qr.getWidth() / 6;
            int side = modules * (dpi / 25);
            var screen = new BufferedImage(side, side, BufferedImage.TYPE_INT_RGB);
            var graphics = screen.createGraphics();
            graphics.setRenderingHint(java.awt.RenderingHints.KEY_INTERPOLATION,
                    java.awt.RenderingHints.VALUE_INTERPOLATION_NEAREST_NEIGHBOR);
            graphics.drawImage(qr, 0, 0, side, side, null);
            graphics.dispose();
            expect(text, screen, 1920, 1080, 370, 0, 0.99, 0, true);
            expect(text, screen, 1280, 720, 470, 90, 0.73, 0.03, false);
        }
        expect(text, qr, 640, 480, 394, 180, 0.58, -0.03, true);
        expect(text, qr, 1920, 1080, 365, 270, 0.48, 0, false);
        expect(text, qr, 1920, 1080, 680, 270, 0.94, -0.025, true);
        if (QrFrame.decode(ByteBuffer.allocate(200), 20, 1, 0, 0, 20, 10, 0) != null ||
            QrFrame.decode(ByteBuffer.allocate(198), 20, 1, 0, 0, 20, 10, 0) != null)
            throw new AssertionError("Blank or truncated frame did not fail cleanly");
        verifyRotation();
        System.out.println("PASS 13 transformed YUV frames, 5 monitor scalings, padded/strided planes, blank/truncated frames and pixel rotation");

        // Model the size of a future Base45 QR before choosing a wire format.
        if (text.startsWith("WD3:")) return;
        String[] parts = text.split("\\.");
        int der = java.util.Base64.getUrlDecoder().decode(parts[6]).length;
        int estimatedBytes = 1 + 16 + 2 + 8 + 16 + 32 + der + 4;
        String alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
        var binaryModel = new StringBuilder("WD3:");
        for (int i = 0; i < (estimatedBytes * 3 + 1) / 2; i++) binaryModel.append(alphabet.charAt(i % alphabet.length()));
        var matrix = new QRCodeWriter().encode(binaryModel.toString(), BarcodeFormat.QR_CODE, 0, 0,
            Map.of(EncodeHintType.ERROR_CORRECTION, "M", EncodeHintType.MARGIN, 0));
        System.out.println("Base45 model, same full CA and secret: " + matrix.getWidth() + " modules");
    }

    private static void expect(String text, BufferedImage qr, int w, int h, int size, int rotation,
                               double light, double perspective, boolean strided) {
        int pixelStride = strided ? 2 : 1;
        int left = 5, top = 3, initial = 9;
        int rowStride = (w + 12) * pixelStride + 11;
        var plane = ByteBuffer.allocate(initial + (h + top) * rowStride);
        plane.position(initial);
        for (int y = 0; y < h; y++) {
            double t = (y - (h - size) / 2.0) / size;
            double v = t * (1 + perspective) / (1 - perspective + 2 * perspective * t);
            double width = size * (1 + perspective * (2 * t - 1));
            for (int x = 0; x < w; x++) {
                double u = (x - (w - width) / 2.0) / width;
                boolean dark = v >= 0 && v < 1 && u >= 0 && u < 1 &&
                    (qr.getRGB((int)(u * qr.getWidth()), (int)(v * qr.getHeight())) & 255) < 128;
                double gradient = .83 + .17 * x / w;
                int value = (int) ((dark ? 18 : 245) * light * gradient) + ((y + x * 7) % 7 - 3);
                plane.put(initial + (top + y) * rowStride + (left + x) * pixelStride, (byte)value);
            }
        }
        String decoded = QrFrame.decode(plane, rowStride, pixelStride, left, top, w, h, rotation);
        if (!text.equals(decoded))
            throw new AssertionError("Frame failed: " + w + "x" + h + " QR " + size + " rotation " + rotation);
    }

    private static void verifyRotation() {
        var plane = ByteBuffer.wrap(new byte[] {1, 2, 3, 4, 5, 6});
        var actual = QrFrame.copy(plane, 3, 1, 0, 0, 3, 2, 90, 1);
        if (actual.width() != 2 || actual.height() != 3 ||
            !java.util.Arrays.equals(actual.pixels(), new byte[] {4, 1, 5, 2, 6, 3}))
            throw new AssertionError("Unexpected rotation or dimensions");
    }
}
