using System.Security.Cryptography;
using System.Text;

namespace Yohuke.LiveRecorder.Standalone.ServerHost;

internal sealed class DatabaseCredentials
{
    private readonly byte[] secret;
    internal DatabaseCredentials(string root)
    {
        var path = Path.Combine(root, "standalone", "database.key");
        if (!File.Exists(path))
        {
            if (File.Exists(Path.Combine(root, "database", "WiredTiger")))
            {
                throw new InvalidDataException("数据库凭据缺失，请恢复完整的数据目录。");
            }
            StandaloneFiles.Save(path, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        }
        secret = Convert.FromHexString(StandaloneFiles.Read<string>(path));
        if (secret.Length != 32)
        {
            throw new InvalidDataException("数据库凭据无效。");
        }
    }

    internal string Password(string user) => Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(user)));
    internal string Uri(int port, string user) => $"mongodb://{user}:{Password(user)}@127.0.0.1:{port}/?authSource=admin&directConnection=true";
}
