package com.wolfdeck.transport;

import com.google.zxing.BinaryBitmap;
import com.google.zxing.RGBLuminanceSource;
import com.google.zxing.ReaderException;
import com.google.zxing.common.HybridBinarizer;
import com.google.zxing.qrcode.QRCodeReader;
import java.io.ByteArrayInputStream;
import java.security.cert.CertificateFactory;
import java.security.cert.X509Certificate;
import java.time.Instant;
import java.util.Base64;
import java.util.UUID;

public final class PairingInvitation {
    public final String serverName;
    public final int port;
    public final UUID id;
    public final X509Certificate authority;
    public final String secret;
    public final String address;

    private PairingInvitation(String serverName, int port, UUID id, X509Certificate authority, String secret, String address) {
        this.serverName = serverName;
        this.port = port;
        this.id = id;
        this.authority = authority;
        this.secret = secret;
        this.address = address;
    }

    public static String decodeImage(int width, int height, int[] pixels) throws ReaderException {
        if (width <= 0 || height <= 0 || (long) width * height != pixels.length || pixels.length > 4_000_000)
            throw new IllegalArgumentException("Invalid QR image size");
        var source = new RGBLuminanceSource(width, height, pixels);
        return new QRCodeReader().decode(new BinaryBitmap(new HybridBinarizer(source)),
                java.util.Collections.singletonMap(com.google.zxing.DecodeHintType.TRY_HARDER, Boolean.TRUE)).getText();
    }

    public static String tryDecodeImage(int width, int height, int[] pixels) {
        try { return decodeImage(width, height, pixels); }
        catch (ReaderException ignored) { return null; }
    }

    public static final class Expired extends IllegalArgumentException {
        public Expired() { super("Invitation expired"); }
    }

    public static PairingInvitation parse(String text, Instant now) throws java.security.cert.CertificateException {
        if (text.length() > 1200) throw new IllegalArgumentException("QR too long");
        if (text.startsWith("WD3:")) text = expandCompact(text.substring(4));
        var parts = text.split("\\.", -1);
        boolean local = parts.length == 7 && parts[0].equals("WD1");
        boolean lan = parts.length == 8 && parts[0].equals("WD2") && parts[7].matches("[0-9]{1,3}(-[0-9]{1,3}){3}");
        if ((!local && !lan) || !parts[1].matches("[0-9a-f]{32}") ||
                !parts[2].matches("[0-9]{1,5}") || !parts[3].matches("[0-9]{1,11}") ||
                !parts[4].matches("[0-9a-f]{32}") || !parts[5].matches("[A-Za-z0-9_-]{43}") ||
                !parts[6].matches("[A-Za-z0-9_-]{1,1000}"))
            throw new IllegalArgumentException("Invalid WolfDeck invitation");

        int port = Integer.parseInt(parts[2]);
        var expires = Instant.ofEpochSecond(Long.parseLong(parts[3]));
        if (!expires.isAfter(now)) throw new Expired();
        if (port < 1 || port > 65535 || (lan && port != 47440) || expires.isAfter(now.plusSeconds(150)))
            throw new IllegalArgumentException("Expired or invalid WolfDeck invitation");
        var invitation = parts[4].replaceFirst("^(.{8})(.{4})(.{4})(.{4})(.{12})$", "$1-$2-$3-$4-$5");
        if (invitation.equals("00000000-0000-0000-0000-000000000000"))
            throw new IllegalArgumentException("Invalid invitation id");
        var der = Base64.getUrlDecoder().decode(parts[6]);
        var source = new ByteArrayInputStream(der);
        var ca = (X509Certificate) CertificateFactory.getInstance("X.509").generateCertificate(source);
        if (source.available() != 0 || !java.util.Arrays.equals(der, ca.getEncoded()) || ca.getBasicConstraints() != 0)
            throw new java.security.cert.CertificateException("Invalid invitation trust anchor");
        ca.checkValidity(java.util.Date.from(now));
        return new PairingInvitation(parts[1] + ".wolfdeck.invalid", port, UUID.fromString(invitation), ca,
                parts[5], local ? "127.0.0.1" : parts[7].replace('-', '.'));
    }

    private static String expandCompact(String body) {
        final String alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
        if (body.length() % 3 == 1) throw new IllegalArgumentException("Invalid Base45 length");
        var output = java.nio.ByteBuffer.allocate(body.length() * 2 / 3);
        for (int i = 0; i < body.length();) {
            int low = alphabet.indexOf(body.charAt(i++));
            int middle = alphabet.indexOf(body.charAt(i++));
            boolean pair = i < body.length();
            int high = pair ? alphabet.indexOf(body.charAt(i++)) : 0;
            int value = low + 45 * middle + 2025 * high;
            if (low < 0 || middle < 0 || high < 0 || value > (pair ? 65535 : 255))
                throw new IllegalArgumentException("Invalid Base45 value");
            if (pair) output.putShort((short) value);
            else output.put((byte) value);
        }
        output.flip();
        if (output.remaining() < 79 || output.remaining() > 828)
            throw new IllegalArgumentException("Invalid compact invitation size");
        byte[] host = new byte[16], id = new byte[16], secret = new byte[32], ip = new byte[4];
        output.get(host);
        int port = Short.toUnsignedInt(output.getShort());
        long expiry = output.getLong();
        output.get(id).get(secret).get(ip);
        byte[] authority = new byte[output.remaining()];
        output.get(authority);
        var encoder = Base64.getUrlEncoder().withoutPadding();
        return "WD2." + hex(host) + "." + port + "." + expiry + "." + hex(id) + "." +
                encoder.encodeToString(secret) + "." + encoder.encodeToString(authority) + "." +
                (ip[0] & 255) + "-" + (ip[1] & 255) + "-" + (ip[2] & 255) + "-" + (ip[3] & 255);
    }

    private static String hex(byte[] bytes) {
        var result = new StringBuilder(bytes.length * 2);
        for (byte value : bytes) result.append(Character.forDigit((value & 255) / 16, 16))
                .append(Character.forDigit(value & 15, 16));
        return result.toString();
    }
}
