package com.local.subtitleoverlay;

import java.io.ByteArrayOutputStream;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.nio.charset.Charset;
import java.security.SecureRandom;

/**
 * Minimal RFC 6455 client: text frames, ping/pong, close. Enough for the
 * PC subtitle feed (server -> client JSON text messages).
 */
final class MiniWebSocket {

    interface Listener {
        void onOpen();
        void onText(String text);
    }

    private static final Charset UTF8 = Charset.forName("UTF-8");
    private static final int READ_TIMEOUT_MS = 20000;

    private final SecureRandom random = new SecureRandom();
    private volatile Socket socket;
    private OutputStream out;

    /** Connects, then blocks reading frames until the connection drops or close() is called. */
    void run(String host, int port, String path, Listener listener) throws IOException {
        Socket s = new Socket();
        socket = s;
        try {
            s.connect(new InetSocketAddress(host, port), 5000);
            s.setSoTimeout(READ_TIMEOUT_MS);
            s.setTcpNoDelay(true);
            InputStream in = s.getInputStream();
            out = s.getOutputStream();

            byte[] keyBytes = new byte[16];
            random.nextBytes(keyBytes);
            String key = android.util.Base64.encodeToString(keyBytes, android.util.Base64.NO_WRAP);
            String request = "GET " + path + " HTTP/1.1\r\n"
                    + "Host: " + host + ":" + port + "\r\n"
                    + "Upgrade: websocket\r\n"
                    + "Connection: Upgrade\r\n"
                    + "Sec-WebSocket-Key: " + key + "\r\n"
                    + "Sec-WebSocket-Version: 13\r\n"
                    + "User-Agent: SubtitleOverlay/1.0\r\n"
                    + "\r\n";
            out.write(request.getBytes(UTF8));
            out.flush();

            String statusLine = readHeaders(in);
            if (!statusLine.contains(" 101")) {
                throw new IOException("Handshake rejected: " + statusLine);
            }
            listener.onOpen();
            readLoop(in, listener);
        } finally {
            close();
        }
    }

    void close() {
        Socket s = socket;
        socket = null;
        if (s != null) {
            try { s.close(); } catch (IOException ignored) { }
        }
    }

    private static String readHeaders(InputStream in) throws IOException {
        ByteArrayOutputStream buf = new ByteArrayOutputStream();
        int state = 0;
        while (state < 4) {
            int b = in.read();
            if (b < 0) throw new EOFException("EOF during handshake");
            buf.write(b);
            if ((state == 0 || state == 2) && b == '\r') state++;
            else if ((state == 1 || state == 3) && b == '\n') state++;
            else state = (b == '\r') ? 1 : 0;
            if (buf.size() > 16384) throw new IOException("Handshake too large");
        }
        String all = new String(buf.toByteArray(), UTF8);
        int eol = all.indexOf("\r\n");
        return eol > 0 ? all.substring(0, eol) : all;
    }

    private void readLoop(InputStream in, Listener listener) throws IOException {
        ByteArrayOutputStream message = new ByteArrayOutputStream();
        int messageOpcode = -1;
        while (socket != null) {
            int b0;
            try {
                b0 = in.read();
            } catch (SocketTimeoutException idle) {
                sendFrame(0x9, new byte[0]); // keep-alive ping
                continue;
            }
            if (b0 < 0) throw new EOFException("Server closed connection");
            int b1 = readByte(in);
            boolean fin = (b0 & 0x80) != 0;
            int opcode = b0 & 0x0F;
            boolean masked = (b1 & 0x80) != 0;
            long len = b1 & 0x7F;
            if (len == 126) {
                len = (readByte(in) << 8) | readByte(in);
            } else if (len == 127) {
                len = 0;
                for (int i = 0; i < 8; i++) len = (len << 8) | readByte(in);
            }
            if (len > 8L * 1024 * 1024) throw new IOException("Frame too large");
            byte[] mask = null;
            if (masked) {
                mask = new byte[4];
                readFully(in, mask);
            }
            byte[] payload = new byte[(int) len];
            readFully(in, payload);
            if (mask != null) {
                for (int i = 0; i < payload.length; i++) payload[i] ^= mask[i & 3];
            }

            switch (opcode) {
                case 0x0: // continuation
                case 0x1: // text
                case 0x2: // binary
                    if (opcode != 0x0) {
                        message.reset();
                        messageOpcode = opcode;
                    }
                    message.write(payload);
                    if (fin) {
                        if (messageOpcode == 0x1) {
                            listener.onText(new String(message.toByteArray(), UTF8));
                        }
                        message.reset();
                        messageOpcode = -1;
                    }
                    break;
                case 0x8: // close
                    try { sendFrame(0x8, new byte[0]); } catch (IOException ignored) { }
                    throw new EOFException("Server sent close");
                case 0x9: // ping
                    sendFrame(0xA, payload);
                    break;
                default: // pong or unknown: ignore
                    break;
            }
        }
    }

    private synchronized void sendFrame(int opcode, byte[] payload) throws IOException {
        if (out == null) return;
        ByteArrayOutputStream f = new ByteArrayOutputStream();
        f.write(0x80 | opcode);
        int len = payload.length;
        if (len < 126) {
            f.write(0x80 | len);
        } else {
            f.write(0x80 | 126);
            f.write((len >> 8) & 0xFF);
            f.write(len & 0xFF);
        }
        byte[] mask = new byte[4];
        random.nextBytes(mask);
        f.write(mask);
        for (int i = 0; i < len; i++) f.write(payload[i] ^ mask[i & 3]);
        out.write(f.toByteArray());
        out.flush();
    }

    private static int readByte(InputStream in) throws IOException {
        int b = in.read();
        if (b < 0) throw new EOFException();
        return b;
    }

    private static void readFully(InputStream in, byte[] dst) throws IOException {
        int off = 0;
        while (off < dst.length) {
            int n = in.read(dst, off, dst.length - off);
            if (n < 0) throw new EOFException();
            off += n;
        }
    }
}
