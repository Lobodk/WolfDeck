package com.wolfdeck.transport;

import java.net.InetAddress;
import java.net.Proxy;
import java.net.URI;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.KeyStore;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.util.Collections;
import java.util.function.Consumer;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLParameters;
import javax.net.ssl.TrustManager;
import javax.net.ssl.TrustManagerFactory;
import javax.net.ssl.X509TrustManager;
import org.java_websocket.client.WebSocketClient;
import org.java_websocket.drafts.Draft_6455;
import org.java_websocket.handshake.ServerHandshake;
import org.java_websocket.protocols.Protocol;

public final class LoopbackClient {
    private static final String SUBPROTOCOL = "wolfdeck.v1";
    private static final int REQUEST_LIMIT = 16 * 1024;
    private static final int RESPONSE_LIMIT = 64 * 1024;
    private final WebSocketClient socket;

    public LoopbackClient(String serverName, InetAddress address, int port, X509Certificate authority,
                          Consumer<String> message, Consumer<Exception> failure, Consumer<Integer> closed)
            throws GeneralSecurityException, java.io.IOException {
        this(serverName, address, port, authority, message, failure, closed, false);
    }

    public LoopbackClient(String serverName, InetAddress address, int port, X509Certificate authority,
                          Consumer<String> message, Consumer<Exception> failure, Consumer<Integer> closed,
                          boolean pairing)
            throws GeneralSecurityException, java.io.IOException {
        this(serverName, address, port, authority, message, failure, closed, pairing ? "/v1/pair" : "/v1/probe",
                null, null);
    }

    public LoopbackClient(String serverName, InetAddress address, int port, X509Certificate authority,
                          Consumer<String> message, Consumer<Exception> failure, Consumer<Integer> closed,
                          String path, SocketBinding binding, java.util.Map<String, String> headers)
            throws GeneralSecurityException, java.io.IOException {
        if (!serverName.matches("[0-9a-f]{32}\\.wolfdeck\\.invalid")) {
            throw new IllegalArgumentException("Invalid WolfDeck server name");
        }
        if (address.getAddress().length != 4 || port < 1 || port > 65535 ||
                (!address.isLoopbackAddress() && (binding == null || !address.isSiteLocalAddress())) ||
                !("/v1/pair".equals(path) || "/v1/probe".equals(path) || "/v1/session".equals(path))) {
            throw new IllegalArgumentException("Expected an authorized IPv4 endpoint");
        }
        var peer = InetAddress.getByAddress(serverName, address.getAddress());
        authority.checkValidity();
        if (authority.getBasicConstraints() != 0) throw new IllegalArgumentException("Expected a WolfDeck CA");

        SSLContext tls = SSLContext.getInstance("TLS");
        tls.init(null, new TrustManager[] { trustFor(authority, serverName) }, null);

        var draft = new Draft_6455(Collections.emptyList(), Collections.singletonList(new Protocol(SUBPROTOCOL)),
                "/v1/pair".equals(path) ? 4096 : RESPONSE_LIMIT);
        socket = new WebSocketClient(URI.create("wss://" + serverName + ":" + port + path), draft, headers, 5000) {
            @Override
            protected void onSetSSLParameters(SSLParameters parameters) {
                super.onSetSSLParameters(parameters);
                var modern = java.util.Arrays.stream(parameters.getProtocols())
                        .filter(version -> version.equals("TLSv1.2") || version.equals("TLSv1.3"))
                        .toArray(String[]::new);
                parameters.setProtocols(modern);
            }
            @Override public void onOpen(ServerHandshake handshake) {}
            @Override public void onMessage(String text) { message.accept(text); }
            @Override public void onMessage(ByteBuffer bytes) { close(1003, "text_required"); }
            @Override public void onError(Exception error) { failure.accept(error); }
            @Override public void onClose(int code, String reason, boolean remote) {
                // Java-WebSocket 1.6.1 passes non-101 status lines to onClose rather than onError.
                if (reason != null && (reason.startsWith("Invalid status code received: 401 ") ||
                        reason.startsWith("Invalid status code received: 403 "))) {
                    failure.accept(new org.java_websocket.exceptions.InvalidHandshakeException("WebSocket upgrade denied"));
                }
                closed.accept(code);
            }
        };
        socket.setProxy(Proxy.NO_PROXY);
        if (binding == null) {
            socket.setSocketFactory(tls.getSocketFactory());
        } else {
            var bound = tls.getSocketFactory().createSocket();
            try {
                binding.bind(bound);
                socket.setSocket(bound);
            } catch (java.io.IOException | RuntimeException error) {
                bound.close();
                throw error;
            }
        }
        socket.setDnsResolver(ignored -> peer);
    }

    @FunctionalInterface
    public interface SocketBinding {
        void bind(Socket socket) throws java.io.IOException;
    }

    public static boolean rejectedHandshake(Exception error) {
        return error instanceof org.java_websocket.exceptions.InvalidHandshakeException;
    }

    public static javax.net.ssl.SSLSocket openPinned(String serverName, InetAddress address, int port,
            X509Certificate authority, SocketBinding binding) throws GeneralSecurityException, java.io.IOException {
        if (!serverName.matches("[0-9a-f]{32}\\.wolfdeck\\.invalid") ||
                !address.isSiteLocalAddress() || address.getAddress().length != 4 || port != 47439 || binding == null)
            throw new IllegalArgumentException("Invalid private asset endpoint");
        authority.checkValidity();
        if (authority.getBasicConstraints() != 0) throw new CertificateException("Expected a WolfDeck CA");
        SSLContext tls = SSLContext.getInstance("TLS");
        tls.init(null, new TrustManager[] { trustFor(authority, serverName) }, null);
        var plain = new Socket(Proxy.NO_PROXY);
        try {
            binding.bind(plain);
            plain.connect(new java.net.InetSocketAddress(address, port), 5000);
            var socket = (javax.net.ssl.SSLSocket) tls.getSocketFactory().createSocket(plain, serverName, port, true);
            var parameters = socket.getSSLParameters();
            parameters.setEndpointIdentificationAlgorithm("HTTPS");
            parameters.setProtocols(java.util.Arrays.stream(parameters.getProtocols())
                    .filter(version -> version.equals("TLSv1.2") || version.equals("TLSv1.3")).toArray(String[]::new));
            socket.setSSLParameters(parameters);
            socket.setSoTimeout(5000);
            socket.startHandshake();
            return socket;
        } catch (java.io.IOException | RuntimeException error) {
            plain.close();
            throw error;
        }
    }

    private static X509TrustManager trustFor(X509Certificate authority, String serverName)
            throws GeneralSecurityException, java.io.IOException {
        KeyStore anchors = KeyStore.getInstance(KeyStore.getDefaultType());
        anchors.load(null, null);
        anchors.setCertificateEntry("installation", authority);
        TrustManagerFactory factory = TrustManagerFactory.getInstance(TrustManagerFactory.getDefaultAlgorithm());
        factory.init(anchors);

        for (TrustManager manager : factory.getTrustManagers()) {
            if (manager instanceof X509TrustManager) {
                var pkix = (X509TrustManager) manager;
                return new X509TrustManager() {
                    @Override public X509Certificate[] getAcceptedIssuers() { return pkix.getAcceptedIssuers(); }

                    @Override public void checkClientTrusted(X509Certificate[] chain, String type) throws CertificateException {
                        throw new CertificateException("The diagnostic trust is for servers only");
                    }

                    @Override public void checkServerTrusted(X509Certificate[] chain, String type) throws CertificateException {
                        authority.checkValidity();
                        pkix.checkServerTrusted(chain, type);
                        var names = chain[0].getSubjectAlternativeNames();
                        // Require a signed DNS SAN match in addition to the HTTPS hostname check.
                        if (names == null || names.stream().noneMatch(entry ->
                                Integer.valueOf(2).equals(entry.get(0)) && serverName.equals(entry.get(1)))) {
                            throw new CertificateException("WolfDeck DNS SAN does not match");
                        }
                    }
                };
            }
        }
        throw new GeneralSecurityException("No X.509 trust manager available");
    }

    public boolean connect(long timeoutSeconds) throws InterruptedException {
        return socket.connectBlocking(timeoutSeconds, java.util.concurrent.TimeUnit.SECONDS);
    }

    public void send(String json) {
        if (json.getBytes(StandardCharsets.UTF_8).length > REQUEST_LIMIT) {
            throw new IllegalArgumentException("Message too large");
        }
        socket.send(json);
    }

    public void close() {
        socket.close();
    }
}
