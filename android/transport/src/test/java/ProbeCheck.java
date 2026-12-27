import com.wolfdeck.transport.LoopbackClient;
import java.io.ByteArrayInputStream;
import java.security.cert.CertificateFactory;
import java.security.cert.X509Certificate;
import java.util.Base64;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.TimeUnit;
import javax.net.ssl.SSLHandshakeException;

public class ProbeCheck {
    private static void checkFragmentLimit(boolean tooLarge) throws Exception {
        var draft = new org.java_websocket.drafts.Draft_6455(
                java.util.List.of(), java.util.List.of(), 64 * 1024);
        var received = new LinkedBlockingQueue<String>();
        var listener = new org.java_websocket.client.WebSocketClient(
                java.net.URI.create("wss://127.0.0.1")) {
            @Override public void onOpen(org.java_websocket.handshake.ServerHandshake ignored) {}
            @Override public void onMessage(String text) { received.add(text); }
            @Override public void onError(Exception error) { throw new AssertionError(error); }
            @Override public void onClose(int code, String reason, boolean remote) {}
        };
        var connection = new org.java_websocket.WebSocketImpl(listener, draft);
        var response = """
                {"v":1,"type":"probe.pong","id":"975f0114-5c45-4dfb-8603-49bc6b809fc1","payload":{}}
                """;
        int size = 65_536 + (tooLarge ? 1 : 0);
        byte[] bytes = (response + " ".repeat(size - response.length())).getBytes(java.nio.charset.StandardCharsets.UTF_8);

        var first = new org.java_websocket.framing.TextFrame();
        first.setFin(false);
        first.setPayload(java.nio.ByteBuffer.wrap(bytes, 0, 32_768).slice());
        draft.processFrame(connection, first);

        var continuation = new org.java_websocket.framing.ContinuousFrame();
        continuation.setFin(!tooLarge);
        continuation.setPayload(java.nio.ByteBuffer.wrap(bytes, 32_768, size - 32_768).slice());
        try {
            draft.processFrame(connection, continuation);
        } catch (org.java_websocket.exceptions.LimitExceededException expected) {
            if (!tooLarge || !received.isEmpty()) throw new AssertionError("Unexpected fragment rejection");
            System.out.println("PASS JVM client library rejects 64 KiB + 1 byte before FIN");
            return;
        }
        var assembled = received.poll();
        if (tooLarge || assembled == null || assembled.length() != size)
            throw new AssertionError("Unexpected message assembly");
        System.out.println("PASS JVM client library accepts exactly 64 KiB of fragmented JSON");
    }

    public static void main(String[] args) throws Exception {
        var source = new ByteArrayInputStream(Base64.getDecoder().decode(args[3]));
        var authority = (X509Certificate) CertificateFactory.getInstance("X.509").generateCertificate(source);
        var replies = new LinkedBlockingQueue<String>();
        var errors = new LinkedBlockingQueue<Exception>();
        var client = new LoopbackClient(args[0], java.net.InetAddress.getByName(args[1]), Integer.parseInt(args[2]),
                authority, replies::add, errors::add, ignored -> {});
        try {
            var connected = client.connect(5);
            if (connected != Boolean.parseBoolean(args[4])) throw new AssertionError("Unexpected handshake result");
            if (connected) {
                checkFragmentLimit(false);
                checkFragmentLimit(true);
                client.send("{\"v\":1,\"type\":\"probe.ping\",\"id\":\"975f0114-5c45-4dfb-8603-49bc6b809fc1\",\"payload\":{}}");
                var reply = replies.poll(5, TimeUnit.SECONDS);
                if (reply == null || !reply.contains("\"type\":\"probe.pong\"")) throw new AssertionError("No pong");
                System.out.println("PASS JVM client trusted TLS and ping");
                var runtime = Runtime.getRuntime();
                System.out.println("JVM probe heap used bytes: " + (runtime.totalMemory() - runtime.freeMemory()));
            } else {
                if (!(errors.poll(5, TimeUnit.SECONDS) instanceof SSLHandshakeException))
                    throw new AssertionError("Expected a TLS handshake failure");
                System.out.println("PASS JVM client rejected certificate");
            }
        } finally {
            client.close();
        }
    }
}
