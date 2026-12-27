import com.wolfdeck.transport.LoopbackClient;
import com.wolfdeck.transport.PairingInvitation;
import java.io.BufferedReader;
import java.io.ByteArrayInputStream;
import java.io.InputStreamReader;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.time.Instant;
import java.util.Arrays;
import java.util.Base64;
import java.util.Map;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.TimeUnit;
import java.util.regex.Pattern;
import javax.imageio.ImageIO;

public class LanPairingUiCheck {
    public static void main(String[] args) throws Exception {
        var input = new BufferedReader(new InputStreamReader(System.in));
        var image = ImageIO.read(new ByteArrayInputStream(Base64.getDecoder().decode(input.readLine())));
        int width = image.getWidth(), height = image.getHeight();
        var invitation = PairingInvitation.parse(PairingInvitation.decodeImage(width, height,
                image.getRGB(0, 0, width, height, null, 0, width)), Instant.now());
        var address = InetAddress.getByName(invitation.address);
        if (!address.isSiteLocalAddress()) throw new AssertionError("Expected the private LAN listener");
        var events = new LinkedBlockingQueue<Object>();
        byte[] bearer = new byte[32];
        new SecureRandom().nextBytes(bearer);
        var base64 = Base64.getUrlEncoder().withoutPadding();
        try {
            var pair = new LoopbackClient(invitation.serverName, address, invitation.port, invitation.authority,
                    events::add, events::add, events::add, "/v1/pair", socket -> socket.bind(new InetSocketAddress(address, 0)), Map.of());
            String device;
            try {
                if (!pair.connect(5)) throw new AssertionError("Private pairing connection did not open");
                var verifier = base64.encodeToString(MessageDigest.getInstance("SHA-256").digest(bearer));
                pair.send("{\"v\":1,\"type\":\"pair.request\",\"id\":\"" + invitation.id +
                        "\",\"payload\":{\"secret\":\"" + invitation.secret + "\",\"verifier\":\"" + verifier + "\"}}");
                var confirm = take(events, "pair.confirm");
                System.out.println(field(confirm, "code", "[0-9]{6}"));
                var result = take(events, "pair.result");
                if (!field(result, "status", "[a-z_]+").equals("approved")) throw new AssertionError("Pairing was not approved");
                device = field(result, "deviceId", "[0-9a-f-]{36}");
            } finally { pair.close(); }
            var sessionEvents = new LinkedBlockingQueue<Object>();
            var session = new LoopbackClient(invitation.serverName, address, 47439, invitation.authority,
                    sessionEvents::add, sessionEvents::add, sessionEvents::add, "/v1/session", socket -> socket.bind(new InetSocketAddress(address, 0)),
                    Map.of("X-WolfDeck-Device", device, "Authorization", "Bearer " + base64.encodeToString(bearer)));
            try {
                if (!session.connect(5)) throw new AssertionError("Authenticated private session did not open");
                take(sessionEvents, "session.ready");
                System.out.println("PASS authenticated private session from the Windows QR");
                if (!"close".equals(input.readLine())) throw new AssertionError("Test session was not closed cleanly");
            } finally { session.close(); }
        } finally { Arrays.fill(bearer, (byte) 0); }
    }

    private static String take(LinkedBlockingQueue<Object> events, String type) throws Exception {
        var value = events.poll(20, TimeUnit.SECONDS);
        if (value instanceof String message && field(message, "type", "[a-z.]+").equals(type)) return message;
        throw new AssertionError("Expected " + type);
    }

    private static String field(String json, String name, String format) {
        var value = Pattern.compile("\"" + name + "\":\"(" + format + ")\"").matcher(json);
        if (!value.find()) throw new AssertionError("Missing or invalid " + name);
        return value.group(1);
    }
}
