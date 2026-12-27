import com.wolfdeck.transport.LoopbackClient;
import java.io.ByteArrayInputStream;
import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.net.InetAddress;
import java.security.cert.CertificateFactory;
import java.security.cert.X509Certificate;
import java.util.Base64;
import java.util.Map;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.TimeUnit;

public class SessionAuthCheck {
    public static void main(String[] args) throws Exception {
        var ca = (X509Certificate) CertificateFactory.getInstance("X.509").generateCertificate(
                new ByteArrayInputStream(Base64.getDecoder().decode(args[3])));
        String bearer = new BufferedReader(new InputStreamReader(System.in)).readLine();
        var events = new LinkedBlockingQueue<Object>();
        var client = new LoopbackClient(args[0], InetAddress.getByAddress(new byte[] {127, 0, 0, 1}),
                Integer.parseInt(args[1]), ca, events::add, events::add, events::add, "/v1/session",
                socket -> {}, Map.of("X-WolfDeck-Device", args[2], "Authorization", "Bearer " + bearer));
        try {
            boolean opened = client.connect(5);
            var event = events.poll(3, TimeUnit.SECONDS);
            if (Boolean.parseBoolean(args[4])) {
                if (!opened || !(event instanceof String frame) || !frame.contains("\"type\":\"session.ready\""))
                    throw new AssertionError("Java authenticated session did not open");
            } else if (opened || !(event instanceof Exception error) || !LoopbackClient.rejectedHandshake(error)) {
                throw new AssertionError("Java did not report a rejected authenticated handshake");
            }
        } finally {
            client.close();
        }
    }
}
