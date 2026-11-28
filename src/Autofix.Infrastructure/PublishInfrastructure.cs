using System.Security.Cryptography;
using System.Text;
using Autofix.Application;
using Microsoft.Extensions.Logging;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Autofix.Infrastructure;

public sealed class SkillCatalog : ISkillCatalog
{
    private readonly AutofixConfig _config;
    private readonly ILogger<SkillCatalog> _logger;
    private readonly Dictionary<string, SkillDefinition> _skills = new(StringComparer.OrdinalIgnoreCase);

    public SkillCatalog(AutofixConfig config, ILogger<SkillCatalog> logger)
    {
        _config = config;
        _logger = logger;
        Load();
    }

    public SkillDefinition? Get(string id)
    {
        return _skills.TryGetValue(id, out var skill) ? skill : null;
    }

    public IReadOnlyList<SkillDefinition> List()
    {
        return _skills.Values.OrderBy(s => s.Id).ToList();
    }

    private void Load()
    {
        var root = Path.GetFullPath(_config.Server.SkillsDirectory);
        if (!Directory.Exists(root))
        {
            _logger.LogInformation("Skills directory {Directory} does not exist; publish skills are disabled.", root);
            return;
        }

        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        foreach (var manifestPath in Directory.GetFiles(root, "skill.yaml", SearchOption.AllDirectories))
        {
            try
            {
                var yaml = File.ReadAllText(manifestPath);
                var skill = deserializer.Deserialize<SkillDefinition>(yaml);
                if (skill is null || string.IsNullOrWhiteSpace(skill.Id))
                {
                    continue;
                }

                skill.Directory = Path.GetDirectoryName(manifestPath) ?? root;
                skill.Steps ??= new List<SkillStep>();
                skill.Rollback ??= new List<SkillStep>();
                skill.PostConditions ??= new List<PostCondition>();
                skill.Hash = ComputeHash(skill.Directory);
                _skills[skill.Id] = skill;
                _logger.LogInformation("Loaded publish skill {Skill} v{Version} ({Hash}).", skill.Id, skill.Version, skill.Hash[..8]);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load skill manifest {Manifest}.", manifestPath);
            }
        }
    }

    private static string ComputeHash(string directory)
    {
        var files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var builder = new StringBuilder();
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
            var bytes = File.ReadAllBytes(file);
            builder.Append(relative).Append(':').Append(Convert.ToHexString(SHA256.HashData(bytes))).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }
}

public sealed class Ed25519ReleaseSigner : IReleaseSigner
{
    private readonly byte[] _privateKey;
    private readonly byte[] _publicKey;

    public Ed25519ReleaseSigner(AutofixConfig config)
    {
        var directory = Path.GetFullPath(config.Server.DataDirectory);
        Directory.CreateDirectory(directory);
        var keyPath = Path.Combine(directory, config.Server.ReleaseKeyFile);

        if (File.Exists(keyPath))
        {
            _privateKey = Convert.FromBase64String(File.ReadAllText(keyPath).Trim());
        }
        else
        {
            var random = new Org.BouncyCastle.Security.SecureRandom();
            var generator = new Org.BouncyCastle.Crypto.Generators.Ed25519KeyPairGenerator();
            generator.Init(new Org.BouncyCastle.Crypto.Parameters.Ed25519KeyGenerationParameters(random));
            var pair = generator.GenerateKeyPair();
            _privateKey = ((Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters)pair.Private).GetEncoded();
            File.WriteAllText(keyPath, Convert.ToBase64String(_privateKey));
            TryRestrictFile(keyPath);
        }

        if (_privateKey.Length != 32)
        {
            throw new InvalidOperationException("Release signing key must be a 32-byte Ed25519 private key.");
        }

        var privateParameters = new Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters(_privateKey, 0);
        _publicKey = privateParameters.GeneratePublicKey().GetEncoded();
        KeyId = Convert.ToHexString(SHA256.HashData(_publicKey))[..8].ToLowerInvariant();
    }

    public string KeyId { get; }

    public string PublicKeyBase64 => Convert.ToBase64String(_publicKey);

    public string Sign(string payload)
    {
        var signer = new Org.BouncyCastle.Crypto.Signers.Ed25519Signer();
        signer.Init(true, new Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters(_privateKey, 0));
        var data = Encoding.UTF8.GetBytes(payload);
        signer.BlockUpdate(data, 0, data.Length);
        return Convert.ToBase64String(signer.GenerateSignature());
    }

    public bool Verify(string payload, string signature, string publicKeyBase64)
    {
        return VerifyWithPublicKey(payload, signature, string.IsNullOrWhiteSpace(publicKeyBase64) ? PublicKeyBase64 : publicKeyBase64);
    }

    public static bool VerifyWithPublicKey(string payload, string signature, string publicKeyBase64)
    {
        try
        {
            var publicKey = Convert.FromBase64String(publicKeyBase64);
            var verifier = new Org.BouncyCastle.Crypto.Signers.Ed25519Signer();
            verifier.Init(false, new Org.BouncyCastle.Crypto.Parameters.Ed25519PublicKeyParameters(publicKey, 0));
            var data = Encoding.UTF8.GetBytes(payload);
            verifier.BlockUpdate(data, 0, data.Length);
            return verifier.VerifySignature(Convert.FromBase64String(signature));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void TryRestrictFile(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var start = new System.Diagnostics.ProcessStartInfo("icacls")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                start.ArgumentList.Add(path);
                start.ArgumentList.Add("/inheritance:r");
                start.ArgumentList.Add("/grant:r");
                start.ArgumentList.Add($"{Environment.UserName}:(R,W)");
                using var process = System.Diagnostics.Process.Start(start);
                process?.WaitForExit(5000);
            }
            else
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch
        {
            // Best effort; the key file is still protected by the data directory ACL.
        }
    }
}

public sealed class HttpHealthChecker : IHealthChecker
{
    private readonly IHttpClientFactory _httpClientFactory;

    public HttpHealthChecker(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public async Task<HealthCheckResult> CheckAsync(
        IEnumerable<PostCondition> conditions,
        CancellationToken cancellationToken = default)
    {
        var details = new List<string>();
        var ok = true;
        var client = _httpClientFactory.CreateClient("health");
        client.Timeout = TimeSpan.FromSeconds(20);

        foreach (var condition in conditions)
        {
            if (string.IsNullOrWhiteSpace(condition.Url))
            {
                continue;
            }

            try
            {
                using var response = await client.GetAsync(condition.Url, cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                var statusOk = (int)response.StatusCode == condition.ExpectStatus;
                var containsOk = string.IsNullOrWhiteSpace(condition.ExpectContains) ||
                                 body.Contains(condition.ExpectContains, StringComparison.Ordinal);
                if (!statusOk || !containsOk)
                {
                    ok = false;
                    details.Add($"{condition.Url}: status={(int)response.StatusCode}, expected={condition.ExpectStatus}, contains={containsOk}");
                }
                else
                {
                    details.Add($"{condition.Url}: ok");
                }
            }
            catch (Exception ex)
            {
                ok = false;
                details.Add($"{condition.Url}: {ex.Message}");
            }
        }

        return new HealthCheckResult(ok, details);
    }
}
