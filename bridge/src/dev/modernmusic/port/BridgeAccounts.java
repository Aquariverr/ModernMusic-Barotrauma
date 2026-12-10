package dev.modernmusic.port;

import com.google.zxing.BarcodeFormat;
import com.google.zxing.qrcode.QRCodeWriter;
import dev.modernmusic.auth.*;
import dev.modernmusic.auth.AccountProvider.*;
import java.awt.image.BufferedImage;
import java.io.ByteArrayOutputStream;
import java.net.URI;
import java.nio.file.Path;
import java.time.Instant;
import java.util.*;
import javax.imageio.ImageIO;

/** One independent account and QR flow per platform. Only public profile fields cross the game boundary. */
final class BridgeAccounts {
    private final AccountProvider provider;
    private final RememberedSessionStore store;
    private final boolean shared;
    private volatile AccountSession session;
    private QrChallenge challenge;
    private String handle;
    private AccountSession staged;
    private String ticket;
    private Instant stageExpiry = Instant.EPOCH;

    BridgeAccounts(AccountProvider provider, Path data, boolean shared) {
        this.provider = provider;
        this.shared = shared;
        store = data == null ? null : new RememberedSessionStore(data.resolve(provider.platform().name().toLowerCase(Locale.ROOT)));
        if (!shared && store != null && store.exists()) {
            try {
                AccountSession saved = store.load();
                if (saved.cookie().platform() == provider.platform()) session = saved;
            } catch (AuthException invalid) {
                // A damaged file should still allow a new login.
            }
        }
    }

    SessionCookie cookie() {
        AccountSession current = session;
        return current == null ? null : current.cookie();
    }

    synchronized void expire(SessionCookie expired) {
        if (cookie() != expired) return;
        if (shared) session = null;
        else logout();
    }

    Map<String,Object> profile() {
        AccountSession current = session;
        return shared ? Map.of("loggedIn", current != null, "saved", store != null && store.exists())
                : Map.of("loggedIn", current != null, "nickname", current == null ? "" : current.nickname(),
                "avatar", avatarKey(current));
    }

    private static String avatarKey(AccountSession current) {
        return current == null || current.avatar() == null ? "" : current.avatar().toASCIIString();
    }

    URI avatar(String expected) {
        AccountSession current = session;
        if (shared || expected.isEmpty() || !expected.equals(avatarKey(current))) return null;
        return dev.modernmusic.provider.ProviderUris.avatar(provider.platform(), expected);
    }

    synchronized Map<String,Object> login(String input, boolean remember) {
        if (shared) {
            if (session != null || store != null && store.exists()) throw new AuthException("shared_already_bound");
            return stage(provider.validate(SessionCookie.parse(input, provider.platform())));
        }
        return save(provider.validate(SessionCookie.parse(input, provider.platform())), remember);
    }

    synchronized Map<String,Object> restore() {
        if (!shared || store == null || !store.exists()) throw new AuthException("restore_failed");
        AccountSession prior = store.load();
        if (prior.cookie().platform() != provider.platform()) throw new AuthException("restore_failed");
        session = privateSession(provider.validate(prior.cookie()));
        return profile();
    }

    synchronized Map<String,Object> persist() {
        if (!shared || session == null || store == null) throw new AuthException("storage_error");
        store.save(session);
        return profile();
    }

    private static AccountSession privateSession(AccountSession accepted) {
        return new AccountSession(accepted.userId(), "", accepted.cookie(), accepted.validatedAt());
    }

    private Map<String,Object> stage(AccountSession accepted) {
        staged = privateSession(accepted);
        ticket = UUID.randomUUID().toString();
        stageExpiry = Instant.now().plusSeconds(45);
        return Map.of("candidate", ticket);
    }

    synchronized Map<String,Object> commit(String requested) {
        if (!shared || session != null || staged == null || !Objects.equals(ticket, requested)
                || !stageExpiry.isAfter(Instant.now())) throw new AuthException("shared_expired");
        return save(staged, true);
    }

    synchronized Map<String,Object> cancel() {
        challenge = null;
        handle = null;
        staged = null;
        ticket = null;
        return profile();
    }

    synchronized Map<String,Object> sms(PhoneLogin phone, String code, boolean remember) {
        if (code != null) return save(provider.loginSms(phone, PhoneLogin.code(code)), remember);
        provider.sendSms(phone);
        return Map.of("sent", true);
    }

    private Map<String,Object> save(AccountSession accepted, boolean remember) {
        if (store != null) {
            if (remember) store.save(accepted);
            else if (store.exists()) store.clear();
        }
        session = accepted;
        return cancel();
    }

    synchronized Map<String,Object> logout() {
        if (store != null && store.exists()) store.clear();
        session = null;
        return cancel();
    }

    synchronized Map<String,Object> begin(String method) {
        if (shared && (provider.platform() != dev.modernmusic.domain.MusicPlatform.NETEASE || session != null
                || store != null && store.exists()))
            throw new AuthException("qr_unavailable");
        cancel();
        QrMethod selected = method == null ? provider.qrMethods().getFirst() : QrMethod.valueOf(method.toUpperCase(Locale.ROOT));
        if (!provider.qrMethods().contains(selected)) throw new AuthException("qr_unavailable");
        challenge = provider.beginQr(selected);
        handle = UUID.randomUUID().toString();
        return Map.of("challenge", handle, "expiresAt", challenge.expiresAt().toEpochMilli(),
                "image", png(challenge.content()));
    }

    synchronized Map<String,Object> poll(String requested, boolean remember) {
        QrPoll result;
        if (challenge == null || !Objects.equals(handle, requested)) {
            return Map.of("state", "expired", "verificationUrl", "");
        }
        result = challenge.expiresAt().isAfter(Instant.now()) ? provider.pollQr(challenge) : new QrPoll(QrState.EXPIRED, null);
        Map<String,Object> state = new HashMap<>();
        if (result.state() == QrState.AUTHORIZED) {
            AccountSession accepted = provider.validate(result.cookie());
            if (shared) {
                cancel();
                state.putAll(stage(accepted));
            } else state.putAll(save(accepted, remember));
        }
        else if (result.state() == QrState.EXPIRED || result.state() == QrState.CANCELLED) {
            handle = null;
            challenge = null;
        }
        state.put("state", result.state().name().toLowerCase(Locale.ROOT));
        state.put("verificationUrl", result.verificationUri() == null ? "" : result.verificationUri().toASCIIString());
        return state;
    }

    private static String png(String content) {
        try {
            int size = 256;
            var bits = new QRCodeWriter().encode(content, BarcodeFormat.QR_CODE, size, size);
            var image = new BufferedImage(size, size, BufferedImage.TYPE_BYTE_BINARY);
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) image.setRGB(x, y, bits.get(x, y) ? 0xff000000 : 0xffffffff);
            }
            var bytes = new ByteArrayOutputStream();
            ImageIO.write(image, "png", bytes);
            return Base64.getEncoder().encodeToString(bytes.toByteArray());
        } catch (Exception invalid) {
            throw new AuthException("invalid_response");
        }
    }
}
