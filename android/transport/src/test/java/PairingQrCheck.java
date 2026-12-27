import com.wolfdeck.transport.PairingInvitation;
import java.time.Instant;
import javax.imageio.ImageIO;

public class PairingQrCheck {
    public static void main(String[] args) throws Exception {
        var image = ImageIO.read(System.in);
        var text = PairingInvitation.decodeImage(image.getWidth(), image.getHeight(),
                image.getRGB(0, 0, image.getWidth(), image.getHeight(), null, 0, image.getWidth()));
        try {
            PairingInvitation.parse(text, Instant.now());
        } catch (IllegalArgumentException error) {
            // Report the validation stage without printing QR contents.
            throw new IllegalStateException("Decoded invitation failed field or deadline validation", error);
        }
        rejects(text, Instant.now().plusSeconds(180));
        rejects(text.replaceFirst("^WD[123]", "WD9"), Instant.now());
        if (text.startsWith("WD3:")) rejects(text.substring(0, text.length() - 3) + "~~~", Instant.now());
        // Consumed by the parent process, never forwarded to the console or a file.
        if (args.length == 0) System.out.print(text);
    }

    private static void rejects(String text, Instant now) throws Exception {
        try {
            PairingInvitation.parse(text, now);
            throw new AssertionError("Invalid QR accepted");
        } catch (IllegalArgumentException expected) { }
    }
}
