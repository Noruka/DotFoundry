using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>Passkeys against a software authenticator that answers like a browser's (none attestation, ES256).</summary>
[Collection(SignInSettingsCollection.Name)]
public class PasskeyTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly Uri Site = new("https://example.com/admin/settings");

    [Fact]
    public async Task A_passkey_is_added_signs_in_once_per_challenge_and_can_be_removed()
    {
        pg.SkipIfUnavailable();
        await using var setup = await InstanceEmailTests.StartAsync(pg);
        await InstanceEmailTests.ConfigureAsync(setup);
        var email = $"passkey-{Guid.NewGuid():N}@example.com";
        using var scope = setup.Provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var passkeys = scope.ServiceProvider.GetRequiredService<AccountPasskeys>();
        InstanceEmailTests.Ok(await users.CreateAsync(new AppUser { UserName = email, Email = email, DisplayName = "Pass Key" }, "Some-password-1"));
        var user = (await users.FindByEmailAsync(email))!;
        Assert.True(await passkeys.IsAvailableAsync());

        // Registering: the authenticator answers the creation options; a name too long is DF0555.
        var authenticator = new SoftwareAuthenticator("example.com");
        var creation = await passkeys.BeginRegistrationAsync(user, Site);
        Assert.Equal(new Uri("https://example.com"), creation.Origin);
        var credential = authenticator.Create(creation.OptionsJson, "https://example.com");
        var tooLong = await Assert.ThrowsAsync<DotFoundry.Tables.FieldValidationException>(() => passkeys.CompleteRegistrationAsync(user, creation, credential, new string('x', 101)));
        Assert.Contains(PasskeyErrors.Limit, tooLong.Message);
        var added = await passkeys.CompleteRegistrationAsync(user, creation, credential, "Laptop");
        Assert.Equal("Laptop", Assert.Single(await passkeys.ListAsync(user)).Name);

        // Another user's ceremony cannot store the passkey on this account.
        var otherEmail = $"other-{Guid.NewGuid():N}@example.com";
        InstanceEmailTests.Ok(await users.CreateAsync(new AppUser { UserName = otherEmail, Email = otherEmail }, "Some-password-1"));
        var other = (await users.FindByEmailAsync(otherEmail))!;
        var foreign = await passkeys.BeginRegistrationAsync(other, Site);
        var stolen = await Assert.ThrowsAsync<DotFoundry.Tables.PlatformException>(() =>
            passkeys.CompleteRegistrationAsync(user, foreign, authenticator.Create(foreign.OptionsJson, "https://example.com"), "Stolen"));
        Assert.Contains(PasskeyErrors.Rejected, stolen.Message);

        // Signing in: the right site works; a phishing origin or a replayed answer does not.
        var request = await passkeys.BeginSignInAsync(Site);
        var answer = authenticator.Get(request.OptionsJson, "https://example.com");
        Assert.Equal(user.Id, (await passkeys.CompleteSignInAsync(request, answer)).Id);
        await Assert.ThrowsAsync<DotFoundry.Tables.PlatformException>(() => passkeys.CompleteSignInAsync(request, answer));
        var phishing = await passkeys.BeginSignInAsync(Site);
        await Assert.ThrowsAsync<DotFoundry.Tables.PlatformException>(() => passkeys.CompleteSignInAsync(phishing, authenticator.Get(phishing.OptionsJson, "https://example.org")));

        // A locked account cannot sign in with its passkey.
        InstanceEmailTests.Ok(await users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue));
        var locked = await passkeys.BeginSignInAsync(Site);
        await Assert.ThrowsAsync<DotFoundry.Tables.PlatformException>(() => passkeys.CompleteSignInAsync(locked, authenticator.Get(locked.OptionsJson, "https://example.com")));
        InstanceEmailTests.Ok(await users.SetLockoutEndDateAsync(user, null));

        await passkeys.RenameAsync(user, added.Id, "Work laptop");
        Assert.Equal("Work laptop", Assert.Single(await passkeys.ListAsync(user)).Name);
        Assert.Equal(1, await passkeys.RemoveAllAsync(user));
        Assert.Empty(await passkeys.ListAsync(user));
        var removed = await passkeys.BeginSignInAsync(Site);
        await Assert.ThrowsAsync<DotFoundry.Tables.PlatformException>(() => passkeys.CompleteSignInAsync(removed, authenticator.Get(removed.OptionsJson, "https://example.com")));

        // The person was told about the new passkey.
        await setup.DispatchAsync();
        Assert.Contains(setup.Smtp.Messages, m => m.Subject?.Contains("passkey was added") == true && m.To.Mailboxes.Single().Address == email);
    }

    /// <summary>A platform authenticator with one ES256 key per credential, user presence and verification.</summary>
    private sealed class SoftwareAuthenticator(string rpId)
    {
        private readonly Dictionary<string, (ECDsa Key, byte[] UserHandle)> _credentials = [];
        private uint _counter;

        public string Create(string optionsJson, string origin)
        {
            var options = JsonNode.Parse(optionsJson)!;
            var userHandle = FromB64(options["user"]!["id"]!.GetValue<string>());
            var id = RandomNumberGenerator.GetBytes(16);
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            _credentials[B64(id)] = (key, userHandle);
            var clientData = ClientData("webauthn.create", options["challenge"]!.GetValue<string>(), origin);
            var parameters = key.ExportParameters(false);
            var cose = Cbor.Map((Cbor.Int(1), Cbor.Int(2)), (Cbor.Int(3), Cbor.Int(-7)), (Cbor.Int(-1), Cbor.Int(1)),
                (Cbor.Int(-2), Cbor.Bytes(parameters.Q.X!)), (Cbor.Int(-3), Cbor.Bytes(parameters.Q.Y!)));
            var authData = Concat(SHA256.HashData(Encoding.UTF8.GetBytes(rpId)), [0x45], Counter(), new byte[16],
                [(byte)(id.Length >> 8), (byte)id.Length], id, cose);
            var attestation = Cbor.Map((Cbor.Text("fmt"), Cbor.Text("none")), (Cbor.Text("attStmt"), Cbor.Map()), (Cbor.Text("authData"), Cbor.Bytes(authData)));
            return JsonSerializer.Serialize(new
            {
                id = B64(id), rawId = B64(id), type = "public-key", authenticatorAttachment = "platform", clientExtensionResults = new { },
                response = new { clientDataJSON = B64(clientData), attestationObject = B64(attestation), transports = new[] { "internal" } },
            });
        }

        public string Get(string optionsJson, string origin)
        {
            var options = JsonNode.Parse(optionsJson)!;
            var (id, (key, userHandle)) = _credentials.First();
            var clientData = ClientData("webauthn.get", options["challenge"]!.GetValue<string>(), origin);
            var authData = Concat(SHA256.HashData(Encoding.UTF8.GetBytes(rpId)), [0x05], Counter());
            var signature = key.SignData(Concat(authData, SHA256.HashData(clientData)), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            return JsonSerializer.Serialize(new
            {
                id, rawId = id, type = "public-key", authenticatorAttachment = "platform", clientExtensionResults = new { },
                response = new { clientDataJSON = B64(clientData), authenticatorData = B64(authData), signature = B64(signature), userHandle = B64(userHandle) },
            });
        }

        private byte[] Counter()
        {
            var value = ++_counter;
            return [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
        }

        private static byte[] ClientData(string type, string challenge, string origin)
            => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type, challenge, origin, crossOrigin = false }));

        private static byte[] Concat(params byte[][] parts) => [.. parts.SelectMany(p => p)];

        private static string B64(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static byte[] FromB64(string value)
        {
            var text = value.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(text.PadRight(text.Length + (4 - text.Length % 4) % 4, '='));
        }
    }

    /// <summary>The few CBOR items an attestation needs.</summary>
    private static class Cbor
    {
        public static byte[] Int(int value) => value >= 0 ? Head(0, (ulong)value) : Head(1, (ulong)(-1 - value));
        public static byte[] Bytes(byte[] value) => [.. Head(2, (ulong)value.Length), .. value];
        public static byte[] Text(string value) => [.. Head(3, (ulong)Encoding.UTF8.GetByteCount(value)), .. Encoding.UTF8.GetBytes(value)];
        public static byte[] Map(params (byte[] Key, byte[] Value)[] entries) => [.. Head(5, (ulong)entries.Length), .. entries.SelectMany(e => e.Key.Concat(e.Value))];

        private static byte[] Head(int major, ulong value) => value switch
        {
            < 24 => [(byte)((major << 5) | (int)value)],
            <= byte.MaxValue => [(byte)((major << 5) | 24), (byte)value],
            _ => [(byte)((major << 5) | 25), (byte)(value >> 8), (byte)value],
        };
    }
}
