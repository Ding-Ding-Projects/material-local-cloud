namespace LocalCloud.Desktop.Features.Checks;

public static class AuthenticatorChecks
{
    /// <summary>Draws a matrix as a BGRA picture with a quiet zone, the way a screen shows it, so the shared reader can decode it.</summary>
    private static (byte[] Pixels, int Size) Draw(bool[,] m, int scale = 6)
    {
        var n = m.GetLength(0); var size = (n + 8) * scale; var px = new byte[size * size * 4];
        Array.Fill(px, (byte)255);
        for (var r = 0; r < n; r++) for (var c = 0; c < n; c++)
            if (m[r, c]) for (var y = 0; y < scale; y++) for (var x = 0; x < scale; x++) { var i = (((r + 4) * scale + y) * size + (c + 4) * scale + x) * 4; px[i] = px[i + 1] = px[i + 2] = 0; px[i + 3] = 255; }
        return (px, size);
    }

    public static void Run(Checker c)
    {
        var path = Path.Combine(c.Scratch, "auth", "authenticator.bin");
        var vault = new AuthenticatorVault(new DpapiProtector(), path); vault.Load();
        var secret = Totp.NewSecret();
        OtpAccountRules.TryCreate("Example", "me@example.invalid", Base32.Encode(secret), "SHA1", 6, 30, out var a, out var err);
        c.Check("authenticator: manual base32 account is valid", a is not null && err.Length == 0);
        c.Check("authenticator: a bad secret and a bad digit count are refused", !OtpAccountRules.TryCreate("x", "y", "!!!", "SHA1", 6, 30, out _, out _) && !OtpAccountRules.TryCreate("x", "y", Base32.Encode(secret), "SHA1", 12, 30, out _, out _));
        c.Check("authenticator: added once, a duplicate is noticed", vault.Add(a!) is null && vault.IsDuplicate(a!.Clone()));
        OtpAccountRules.TryCreate("Second", "two", Base32.Encode(Totp.NewSecret()), "SHA256", 8, 60, out var b, out _);
        vault.Add(b!);
        c.Check("authenticator: reorder moves an entry", vault.Move(b!.Id, -1) && vault.Accounts[0].Id == b.Id);
        c.Check("authenticator: rename keeps the secret", vault.Rename(a.Id, "Renamed", "x") is null && vault.Accounts.First(x => x.Id == a.Id).Issuer == "Renamed");
        var reopened = new AuthenticatorVault(new DpapiProtector(), path); reopened.Load();
        c.Check("authenticator: accounts survive a restart", reopened.Accounts.Count == 2 && reopened.Accounts.Any(x => x.SecretBase32 == a.SecretBase32));
        c.Check("authenticator: the file holds no readable issuer or secret", !File.ReadAllText(path).Contains("Renamed") && !File.ReadAllText(path).Contains(a.SecretBase32));

        // Codes, countdown and next-code peek across a rollover.
        var acc = new OtpAccount { SecretBase32 = Base32.Encode(secret) };
        var t0 = DateTimeOffset.FromUnixTimeSeconds(1_700_000_020);
        var r0 = OtpClock.Read(acc, t0); var r1 = OtpClock.Read(acc, t0.AddSeconds(30));
        c.Check("authenticator: countdown counts down to the period boundary", r0.SecondsLeft == 20 && OtpClock.Read(acc, t0.AddSeconds(19)).SecondsLeft == 1);
        c.Check("authenticator: the peek is the next period's code and rollover shows it", r0.NextCode == r1.Code && r0.Code != r0.NextCode);
        c.Check("authenticator: codes are grouped for reading", r0.Grouped.Contains(' ') && r0.Grouped.Replace(" ", "") == r0.Code);
        c.Check("authenticator: expiring within five seconds is flagged", OtpClock.Read(acc, t0.AddSeconds(16)).Expiring && !r0.Expiring);

        // Link round trip with parameters honoured.
        var link = OtpauthUri.Build(new OtpAccount { Issuer = "Acme", Name = "a@b.invalid", SecretBase32 = Base32.Encode(secret), Algorithm = "SHA512", Digits = 8, Period = 45 });
        c.Check("authenticator: link parameters are honoured, not defaulted", OtpauthUri.TryParse(link, out var parsed, out _) && parsed!.Algorithm == "SHA512" && parsed.Digits == 8 && parsed.Period == 45 && parsed.Issuer == "Acme");
        c.Check("authenticator: a non-otpauth link is refused", !OtpauthUri.TryParse("https://example.invalid/?secret=ABC", out _, out _));

        // QR: shown pairing code is read back by the shared reader and matches what is displayed.
        var pairUri = Totp.Uri("Material Local Cloud", "pair", secret);
        var (pixels, size) = Draw(QrCode.Encode(pairUri));
        c.Check("qr: a drawn pairing code is read back by the picture reader into the same account", OtpQrImport.TryFromPixels(pixels, size, size, out var fromPic, out _) && fromPic!.SecretBase32 == Base32.Encode(secret) && fromPic.Issuer == "Material Local Cloud");
        c.Check("qr: the picture file route refuses wrong types and sizes", OtpQrImport.FileProblem("x.txt", 10) is not null && OtpQrImport.FileProblem("x.png", OtpQrImport.MaxFileBytes + 1) is not null && OtpQrImport.FileProblem("x.png", 100) is null);
        c.Check("qr: a blank picture has no code", !OtpQrImport.TryFromPixels(Enumerable.Repeat((byte)255, 200 * 200 * 4).ToArray(), 200, 200, out _, out _));
        c.Check("qr: a migration export code is refused with a reason", !OtpQrImport.TryAccount("otpauth-migration://offline?data=abc", out _, out var mig) && mig.Length > 0);
        var cam = new CameraQrSession(DateTimeOffset.UtcNow);
        var step = cam.Offer(pixels, size, size, DateTimeOffset.UtcNow);
        c.Check("camera: a frame holding the code is accepted and the scan finishes", step.Kind == CameraScanKind.Accepted && cam.Finished && step.Account is not null);
        var cam2 = new CameraQrSession(DateTimeOffset.UtcNow);
        c.Check("camera: a blank frame keeps searching, a stalled camera times out", cam2.Offer(Enumerable.Repeat((byte)255, 100 * 100 * 4).ToArray(), 100, 100, DateTimeOffset.UtcNow).Kind == CameraScanKind.Searching && cam2.Tick(DateTimeOffset.UtcNow.AddMinutes(2)).Kind == CameraScanKind.TimedOut);
        c.Check("camera: cameras are listed colour first and failures are mapped", CameraQrRules.Order([new("1", "Front IR camera"), new("2", "HD camera")])[0].Name == "HD camera" && CameraQrRules.Classify(unchecked((int)0x80070005)) == CameraFailure.PermissionDenied);

        // Exports: ordinary export omits secrets and says so; the backup is encrypted and wrong passphrases fail.
        var plain = AuthenticatorFeature.ExportWithoutSecrets(vault.Accounts);
        c.Check("authenticator: ordinary export omits secrets and says so", !plain.Contains(a.SecretBase32) && plain.Contains("Secrets are not included"));
        var backup = AuthenticatorBackup.Export(vault.Accounts, "correct horse battery", AuthenticatorBackup.MinIterations);
        c.Check("authenticator: the backup is encrypted", !backup.Contains(a.SecretBase32) && !backup.Contains("Renamed"));
        c.Check("authenticator: the backup restores with the passphrase", AuthenticatorBackup.Import(backup, "correct horse battery").Count == 2);
        c.Check("authenticator: a wrong passphrase is refused", Throws(() => AuthenticatorBackup.Import(backup, "wrong passphrase!")));
        c.Check("authenticator: a short passphrase is refused for export", AuthenticatorBackup.PassphraseProblem("short") is not null);

        // The skewed clock.
        var built = new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
        c.Check("authenticator: a clock behind the build or far ahead is reported", AuthenticatorFeature.ClockProblem(built.AddDays(-30), built) == "behind" && AuthenticatorFeature.ClockProblem(built.AddYears(20), built) == "ahead" && AuthenticatorFeature.ClockProblem(built.AddDays(5), built) is null);
        c.Check("authenticator: delete removes it", vault.Delete(a.Id) && vault.Accounts.Count == 1);
    }

    private static bool Throws(Action x) { try { x(); return false; } catch (InvalidDataException) { return true; } }
}
