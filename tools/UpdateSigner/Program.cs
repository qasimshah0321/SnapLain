using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Signs SnapLain updates. The private key lives in this Windows user's key store, never in the repository; the
// matching public key is built into SnapLain (Settings/UpdateService.cs), which refuses anything else.
//   new-key                          make the key (once) and print the public key
//   public-key                       print the public key again
//   backup <file.pem>                save the key, encrypted with a password you type; keep it off this PC
//   restore <file.pem>               put a backed-up key into this Windows user's key store
//   sign <setup.exe> <x.y.z> <update.json>
// Losing the key means installed copies can't be updated any more, only reinstalled by hand: keep a backup.
const string KeyName = "SnapLain update signing";

try
{
    switch (args)
    {
        case ["new-key"]:
            if (CngKey.Exists(KeyName))
                throw new InvalidOperationException("The key already exists. Making a new one would cut off every installed SnapLain.");
            using (var key = CngKey.Create(CngAlgorithm.ECDsaP256, KeyName, new CngKeyCreationParameters { ExportPolicy = CngExportPolicies.AllowExport | CngExportPolicies.AllowPlaintextExport }))
            using (var made = new ECDsaCng(key))
                Console.WriteLine(PublicKey(made));
            return 0;
        case ["public-key"]:
            using (var key = Open())
                Console.WriteLine(PublicKey(key));
            return 0;
        case ["backup", var file]:
            using (var key = Open())
            {
                string password = AskPassword("Password for the backup: ");
                if (password.Length < 12 || password != AskPassword("Again: "))
                    throw new InvalidOperationException("The passwords differ, or are shorter than 12 characters.");
                string pem = key.ExportEncryptedPkcs8PrivateKeyPem(password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
                using var stream = new FileStream(file, FileMode.CreateNew);
                stream.Write(Encoding.ASCII.GetBytes(pem));
            }
            Console.WriteLine($"Saved {file}. Keep it and its password somewhere other than this PC.");
            return 0;
        case ["restore", var file]:
            if (CngKey.Exists(KeyName))
                throw new InvalidOperationException("This Windows user already has the key.");
            using (var read = ECDsa.Create())
            {
                read.ImportFromEncryptedPem(File.ReadAllText(file), AskPassword("Password of the backup: "));
                var made = new CngKeyCreationParameters { ExportPolicy = CngExportPolicies.AllowExport | CngExportPolicies.AllowPlaintextExport };
                made.Parameters.Add(new CngProperty(CngKeyBlobFormat.EccPrivateBlob.Format, EccBlob(read.ExportParameters(true)), CngPropertyOptions.None));
                using var key = CngKey.Create(CngAlgorithm.ECDsaP256, KeyName, made);
            }
            Console.WriteLine("Restored.");
            return 0;
        case ["sign", var setup, var version, var output]:
            using (var key = Open())
            {
                byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    product = "SnapLain",
                    version = Version.Parse(version).ToString(3),
                    file = Path.GetFileName(setup),
                    size = new FileInfo(setup).Length,
                    sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(setup))),
                });
                byte[] signature = key.SignData(payload, HashAlgorithmName.SHA256);
                File.WriteAllText(output, JsonSerializer.Serialize(new { payload = Convert.ToBase64String(payload), signature = Convert.ToBase64String(signature) },
                    new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"Signed {output}: {Encoding.UTF8.GetString(payload)}");
            }
            return 0;
        default:
            Console.Error.WriteLine("Usage: new-key | public-key | backup <file> | restore <file> | sign <setup.exe> <x.y.z> <update.json>");
            return 2;
    }
}
catch (Exception ex) when (ex is CryptographicException or InvalidOperationException or IOException or ArgumentException or FormatException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static ECDsaCng Open() => CngKey.Exists(KeyName) ? new ECDsaCng(CngKey.Open(KeyName))
    : throw new InvalidOperationException("There's no update signing key for this Windows user. Restore the backup.");

static string PublicKey(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

// BCRYPT_ECCKEY_BLOB with the P-256 private magic "ECS2", then X, Y and D.
static byte[] EccBlob(ECParameters p) => [.. "ECS2"u8, .. BitConverter.GetBytes(32), .. p.Q.X!, .. p.Q.Y!, .. p.D!];

static string AskPassword(string prompt)
{
    Console.Write(prompt);
    var typed = new StringBuilder();
    while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } key)
        if (key.Key == ConsoleKey.Backspace) typed.Length = Math.Max(0, typed.Length - 1);
        else typed.Append(key.KeyChar);
    Console.WriteLine();
    return typed.ToString();
}
