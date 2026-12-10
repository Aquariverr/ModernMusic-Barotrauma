package dev.modernmusic.port;

import dev.modernmusic.auth.AccountProvider;
import dev.modernmusic.auth.AccountSession;
import dev.modernmusic.auth.AuthException;
import dev.modernmusic.auth.SessionCookie;
import dev.modernmusic.domain.MusicPlatform;
import dev.modernmusic.provider.MusicException;
import java.awt.image.BufferedImage;
import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.net.URI;
import java.nio.file.Files;
import java.nio.file.Path;
import java.time.Instant;
import java.util.Map;
import javax.imageio.ImageIO;

public final class SharedBridgeSmoke {
    private static final String COOKIE = "MUSIC_U=synthetic-session-only";
    private static final URI AVATAR = URI.create("https://p1.music.126.net/avatar-fixture.jpg");

    private static final class Platform implements AccountProvider {
        int validations;

        @Override public AccountSession validate(SessionCookie cookie) {
            check(cookie.header().equals(COOKIE), "Unexpected synthetic login");
            validations++;
            return new AccountSession("42", "personal-profile-fixture", cookie, Instant.now(), AVATAR);
        }

        @Override public QrChallenge beginQr() {
            return new QrChallenge("synthetic-qr", Instant.now().plusSeconds(30));
        }

        @Override public QrPoll pollQr(QrChallenge challenge) {
            return new QrPoll(QrState.AUTHORIZED, SessionCookie.parse(COOKIE, MusicPlatform.NETEASE));
        }
    }

    public static void main(String[] args) throws Exception {
        Path directory = Path.of(args[0]);
        var platform = new Platform();
        var personal = new BridgeAccounts(platform, directory.resolve("personal"), false);
        var profile = personal.login(COOKIE, true);
        check(Boolean.TRUE.equals(profile.get("loggedIn")) && AVATAR.toASCIIString().equals(profile.get("avatar"))
                && AVATAR.equals(personal.avatar(AVATAR.toASCIIString())), "Personal profile did not expose its own avatar");
        check(personal.avatar("https://p2.music.126.net/different.jpg") == null, "Personal avatar endpoint accepted another resource");
        personal.logout();
        check(personal.avatar(AVATAR.toASCIIString()) == null, "Avatar was available after logout");
        var qr = personal.begin("app");
        check(AVATAR.toASCIIString().equals(personal.poll((String) qr.get("challenge"), false).get("avatar")),
                "QR login did not return personal avatar");

        Path sharedHome = directory.resolve("shared");
        var shared = new BridgeAccounts(platform, sharedHome, true);
        String cancelled = (String) shared.login(COOKIE, true).get("candidate");
        check(shared.cookie() == null, "Staging made an uncommitted account active");
        shared.cancel();
        reject(() -> shared.commit(cancelled));

        var challenge = shared.begin(null);
        var polling = shared.poll((String) challenge.get("challenge"), true);
        check("authorized".equals(polling.get("state")), "Shared QR was not authorized");
        assertPrivate(polling);
        var committed = shared.commit((String) polling.get("candidate"));
        assertPrivate(committed);
        check(Boolean.TRUE.equals(committed.get("loggedIn")) && Boolean.TRUE.equals(committed.get("saved"))
                && shared.avatar(AVATAR.toASCIIString()) == null, "Shared account did not save without avatar");
        Path storage = sharedHome.resolve("netease").resolve("remembered-session.bin");
        if (com.sun.jna.Platform.isWindows())
            check(new String(Files.readAllBytes(storage), java.nio.charset.StandardCharsets.UTF_8).indexOf(COOKIE) < 0,
                    "Server login was stored in plaintext on Windows");

        var restarted = new BridgeAccounts(platform, sharedHome, true);
        check(restarted.cookie() == null, "Server used a restored account before validating it");
        int validations = platform.validations;
        assertPrivate(restarted.restore());
        check(platform.validations == validations + 1 && restarted.cookie() != null,
                "Server restart did not revalidate the saved account");
        restarted.logout();
        check(!Files.exists(storage) && restarted.cookie() == null, "Server logout left saved credentials");

        byte[] scaled = AccountAvatar.thumbnail(png(320, 640));
        var image = ImageIO.read(new ByteArrayInputStream(scaled));
        check(image.getWidth() == 128 && image.getHeight() == 128, "Avatar did not become a bounded square texture");
        try {
            AccountAvatar.thumbnail(png(4097, 2));
            throw new AssertionError("Oversized avatar dimensions were accepted");
        } catch (MusicException expected) { }
        System.out.println("PASS: staged shared logins, QR, Windows credential storage, restore, and personal-only square avatars.");
    }

    private static byte[] png(int width, int height) throws Exception {
        var result = new ByteArrayOutputStream();
        ImageIO.write(new BufferedImage(width, height, BufferedImage.TYPE_INT_RGB), "png", result);
        return result.toByteArray();
    }

    private static void assertPrivate(Map<String,Object> result) {
        check(!result.containsKey("avatar") && !result.containsKey("nickname") && !result.toString().contains(COOKIE),
                "Shared account response exposed the profile or cookie");
    }

    private static void reject(Runnable run) {
        try { run.run(); } catch (AuthException expected) { return; }
        throw new AssertionError("Cancelled enrollment could be committed");
    }

    private static void check(boolean accepted, String failure) {
        if (!accepted) throw new AssertionError(failure);
    }
}
