using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace XCL2.App.Services;

/// <summary>Bind a successful game test to the exact profile chain, current transaction and physical mods directory.</summary>
public sealed record MigrationValidationIdentity(string ProfileHash,string TransactionId,string ModsDirectory)
{
    public static MigrationValidationIdentity Create(IEnumerable<string> orderedProfiles,string transactionId,string modsDirectory)
    {
        var profiles=orderedProfiles.ToArray();
        if(profiles.Length==0||profiles.Any(string.IsNullOrWhiteSpace))throw new InvalidDataException("实例描述链为空或无效，不能沿用游玩验证。");
        if(string.IsNullOrWhiteSpace(transactionId))throw new InvalidDataException("缺少当前迁移记录，不能沿用游玩验证。");
        if(!Path.IsPathFullyQualified(modsDirectory))throw new InvalidDataException("模组目录必须为完整路径。");
        // A serialized array preserves order and boundaries, unlike unframed string concatenation.
        var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(profiles))));
        return new(hash,transactionId,Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsDirectory)));
    }
    public bool Matches(MigrationValidationIdentity other)
        => ProfileHash==other.ProfileHash && TransactionId==other.TransactionId &&
           string.Equals(ModsDirectory,other.ModsDirectory,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
}
