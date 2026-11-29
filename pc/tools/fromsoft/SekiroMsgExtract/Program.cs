// Extracts only the English message bundles from an installed Sekiro (Data*.bhd/bdt), for building a personal
// EN-VI translation source. Usage: SekiroMsgExtract <game folder> <ArchiveKeys.cs from UXM> <out folder>
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

var gameDir = args[0];
var keys = ReadSekiroKeys(File.ReadAllText(args[1]));
var outDir = args[2];
Directory.CreateDirectory(outDir);
string[] wanted = ["/msg/engus/menu.msgbnd.dcx", "/msg/engus/item.msgbnd.dcx"];
var hashes = wanted.ToDictionary(Hash, p => p);
var found = 0;

foreach (var (archive, pem) in keys)
{
  var bhdPath = Path.Combine(gameDir, archive + ".bhd");
  var bdtPath = Path.Combine(gameDir, archive + ".bdt");
  if (!File.Exists(bhdPath)) continue;
  var bhd = DecryptRsa(File.ReadAllBytes(bhdPath), pem);
  if (Encoding.ASCII.GetString(bhd, 0, 4) != "BHD5") { Console.WriteLine($"{archive}: header did not decrypt"); continue; }
  var bucketCount = BitConverter.ToInt32(bhd, 0x10);
  var bucketsOffset = BitConverter.ToInt32(bhd, 0x14);
  for (var b = 0; b < bucketCount; b++)
  {
    var count = BitConverter.ToInt32(bhd, bucketsOffset + b * 8);
    var offset = BitConverter.ToInt32(bhd, bucketsOffset + b * 8 + 4);
    for (var f = 0; f < count; f++)
    {
      var h = offset + f * 40;
      var nameHash = BitConverter.ToUInt32(bhd, h);
      if (!hashes.TryGetValue(nameHash, out var path)) continue;
      var padded = BitConverter.ToInt32(bhd, h + 4);
      var dataOffset = BitConverter.ToInt64(bhd, h + 8);
      var aesOffset = BitConverter.ToInt64(bhd, h + 24);
      var unpadded = BitConverter.ToInt64(bhd, h + 32);
      var bytes = new byte[padded];
      using (var bdt = File.OpenRead(bdtPath)) { bdt.Position = dataOffset; bdt.ReadExactly(bytes); }
      if (aesOffset != 0) DecryptAes(bhd, (int)aesOffset, bytes);
      var length = unpadded > 0 ? (int)unpadded : padded;
      var target = Path.Combine(outDir, Path.GetFileName(path));
      File.WriteAllBytes(target, bytes[..length]);
      Console.WriteLine($"{archive}: {path} -> {target} ({length} bytes, starts {Encoding.ASCII.GetString(bytes, 0, 4)})");
      found++;
    }
  }
}

Console.WriteLine($"extracted {found} of {wanted.Length}");

static uint Hash(string path)
{
  var s = path.ToLowerInvariant().Replace('\\', '/');
  if (!s.StartsWith('/')) s = "/" + s;
  return s.Aggregate(0u, (h, c) => unchecked(h * 37u + c));
}

static Dictionary<string, string> ReadSekiroKeys(string source)
{
  var start = source.IndexOf("SekiroKeys", StringComparison.Ordinal);
  var end = source.IndexOf("SekiroBonusKeys", start, StringComparison.Ordinal);
  var section = source[start..end];
  var result = new Dictionary<string, string>();
  foreach (Match m in Regex.Matches(section, "\\[\"(?<name>Data\\d)\"\\]\\s*=\\s*@?\"(?<pem>-----BEGIN[^\"]+-----END RSA PUBLIC KEY-----)", RegexOptions.Singleline))
  {
    result[m.Groups["name"].Value] = m.Groups["pem"].Value;
  }

  return result;
}

// Raw RSA with the public key on each 256-byte block; each result is left-padded to 255 bytes (BinderTool / UXM).
static byte[] DecryptRsa(byte[] data, string pem)
{
  using var rsa = RSA.Create();
  rsa.ImportFromPem(pem);
  var p = rsa.ExportParameters(false);
  var n = new BigInteger(p.Modulus, isUnsigned: true, isBigEndian: true);
  var e = new BigInteger(p.Exponent, isUnsigned: true, isBigEndian: true);
  var inSize = p.Modulus!.Length;
  var outSize = inSize - 1;
  var output = new MemoryStream();
  for (var pos = 0; pos < data.Length; pos += inSize)
  {
    var block = data.AsSpan(pos, Math.Min(inSize, data.Length - pos));
    var c = new BigInteger(block, isUnsigned: true, isBigEndian: true);
    var m = BigInteger.ModPow(c, e, n).ToByteArray(isUnsigned: true, isBigEndian: true);
    var padded = new byte[outSize];
    m.CopyTo(padded, Math.Max(0, outSize - m.Length));
    output.Write(padded);
  }

  return output.ToArray();
}

// AES-128 ECB, no padding, in place over each listed range [start, end).
static void DecryptAes(byte[] bhd, int at, byte[] bytes)
{
  var key = bhd[at..(at + 16)];
  var rangeCount = BitConverter.ToInt32(bhd, at + 16);
  using var aes = Aes.Create();
  aes.Key = key;
  for (var i = 0; i < rangeCount; i++)
  {
    var start = BitConverter.ToInt64(bhd, at + 20 + i * 16);
    var end = BitConverter.ToInt64(bhd, at + 28 + i * 16);
    if (start == -1 || end == -1 || start == end) continue;
    var plain = aes.DecryptEcb(bytes.AsSpan((int)start, (int)(end - start)), PaddingMode.None);
    plain.CopyTo(bytes, (int)start);
  }
}
