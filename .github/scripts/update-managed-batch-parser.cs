#:property PublishAot=false
#:property NBGV_GitEngine=Disabled
// Run with: dotnet run --file .github/scripts/update-managed-batch-parser.cs
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

const string releases = "https://github.com/microsoft/sqltoolsservice/releases";
const string assetName = "Microsoft.SqlTools.ServiceLayer-portable-net10.0.zip";
const string dllName = "Microsoft.SqlTools.ManagedBatchParser.dll";
var directory = Path.GetFullPath("../../src/DacpacTool/Microsoft.SqlTools.ManagedBatchParser", ScriptDirectory());
var versionFile = Path.Combine(directory, "version.txt");

using var client = new HttpClient();
client.DefaultRequestHeaders.UserAgent.ParseAdd("MSBuild.Sdk.SqlProj-parser-updater/1.0");

// The release redirect is public and doesn't consume GitHub API quota.
using var head = new HttpRequestMessage(HttpMethod.Head, $"{releases}/latest");
using var latest = await client.SendAsync(head);
latest.EnsureSuccessStatusCode();
var url = latest.RequestMessage!.RequestUri!.AbsoluteUri;
var prefix = $"{releases}/tag/";
if (!url.StartsWith(prefix, StringComparison.Ordinal) || !Regex.IsMatch(url[prefix.Length..], @"\A[0-9]+(\.[0-9]+)+\z"))
    throw new InvalidDataException($"Unexpected SQL Tools Service release URL: {url}");

var tag = url[prefix.Length..];
if (File.ReadAllText(versionFile).Trim() == tag)
{
    Console.WriteLine($"ManagedBatchParser is current ({tag})");
    return 0;
}

using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/microsoft/sqltoolsservice/releases/tags/{tag}");
if (Environment.GetEnvironmentVariable("GH_TOKEN") is { Length: > 0 } token)
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

using var response = await client.SendAsync(request);
if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
{
    Console.Error.WriteLine($"GitHub returned {(int)response.StatusCode} for release {tag}. If rate-limited, set GH_TOKEN or retry after the quota resets.");
    return 1;
}
response.EnsureSuccessStatusCode();
using var release = await response.Content.ReadFromJsonAsync<JsonDocument>() ?? throw new InvalidDataException("Missing release metadata.");
var asset = release.RootElement.GetProperty("assets").EnumerateArray().Single(item => item.GetProperty("name").GetString() == assetName);
var expectedDigest = asset.GetProperty("digest").GetString();

using var archiveFile = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
using var download = await client.GetStreamAsync(asset.GetProperty("browser_download_url").GetString());
await download.CopyToAsync(archiveFile);
archiveFile.Position = 0;
var hash = await SHA256.HashDataAsync(archiveFile);
if (!string.Equals(expectedDigest, $"sha256:{Convert.ToHexString(hash)}", StringComparison.OrdinalIgnoreCase))
    throw new InvalidDataException($"SHA-256 verification failed for {assetName}.");

archiveFile.Position = 0;
using var archive = new ZipArchive(archiveFile, ZipArchiveMode.Read);
var parser = archive.Entries.Single(entry => entry.Name == dllName);
if (parser.FullName != dllName || parser.Length == 0)
    throw new InvalidDataException($"Expected a nonempty {dllName} at the archive root.");

using var contents = new MemoryStream();
using (var input = parser.Open())
    await input.CopyToAsync(contents);
File.WriteAllBytes(Path.Combine(directory, dllName), contents.ToArray());
File.WriteAllText(versionFile, tag + "\n");
if (Environment.GetEnvironmentVariable("GITHUB_OUTPUT") is { Length: > 0 } output)
    File.AppendAllText(output, $"tag={tag}\n");
Console.WriteLine($"Updated ManagedBatchParser to {tag}");
return 0;

static string ScriptDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
