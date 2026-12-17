using System.IO.Compression;
using System.Net;
using System.Text;
using SuperDepot;
using SuperDepot.Client;

const string Key = "demo/score";
const string Version = "1.2.0";

int passed = 0;
void Check(bool ok, string name, string detail = "")
{
    if (!ok) throw new Exception(string.IsNullOrEmpty(detail) ? name : name + " :: " + detail);
    Console.WriteLine("PASS " + name);
    passed++;
}

var root = Temp();
try
{
    await OfflineInitMatrix(root);
    await LocalMatrix(root);
    await RemoteMatrix();
}
finally { Directory.Delete(root, true); }
Console.WriteLine($"{passed} passed");

async Task OfflineInitMatrix(string root)
{
    var types = await Run(null, "list-types");
    Check(types.Code == 0 && types.Out.Trim() == "lua-library" && types.Err.Length == 0,
        "cli list-types", types.Out + types.Err);

    var pkg = Path.Combine(root, "init-demo");
    var init = await Run(null, "init", pkg, "--type", "lua-library");
    var manifest = Path.Combine(pkg, "superdepot.json");
    Check(init.Code == 0 && File.Exists(manifest) &&
          init.Out.Contains("请确认并按需修改以下默认字段: key, version, luaDir", StringComparison.Ordinal) &&
          File.ReadAllText(manifest).Contains("\"type\":\"lua-library\"", StringComparison.Ordinal),
        "cli init writes defaults and prompts confirm", init.Out + init.Err);
    var before = File.ReadAllBytes(manifest);
    var again = await Run(null, "init", pkg, "--type", "lua-library");
    Check(again.Code == 1 && again.Err.Contains("ALREADY_EXISTS", StringComparison.Ordinal) &&
          File.ReadAllBytes(manifest).SequenceEqual(before),
        "cli init does not overwrite", again.Err);
    var bad = await Run(null, "init", Path.Combine(root, "bad-type"), "--type", "nope");
    Check(bad.Code == 1 && bad.Err.Contains("UNSUPPORTED_TYPE", StringComparison.Ordinal) &&
          !Directory.Exists(Path.Combine(root, "bad-type")),
        "cli init rejects unknown type", bad.Err);
}

async Task LocalMatrix(string root)
{
    var source = Path.Combine(root, "score");
    WriteTree(source, Sample());
    var store = Path.Combine(root, "store");

    var missing = await Run(LocalHooks(store), "publish", source, "--key", Key);
    Check(missing.Code == 1 && missing.Err.Contains("NOT_REGISTERED", StringComparison.Ordinal) &&
          !File.Exists(PackagePath(store, Version)), "cli row3 publish before register", missing.Err);

    var registered = await Run(LocalHooks(store), "register", Key, "--type", "lua-library");
    var definition = File.ReadAllBytes(Path.Combine(store, "definitions", "demo", "score.json"));
    Check(registered.Code == 0 && Encoding.UTF8.GetString(definition) ==
          "{\"key\":\"demo/score\",\"type\":\"lua-library\"}", "cli row3 register", registered.Err);

    var again = await Run(LocalHooks(store), "register", Key, "--type", "lua-library");
    Check(again.Code == 0 && again.Out.Contains("已存在", StringComparison.Ordinal) &&
          File.ReadAllBytes(Path.Combine(store, "definitions", "demo", "score.json")).SequenceEqual(definition),
        "cli row3 duplicate register", again.Out);

    await RejectPublish(store, source, ManifestJson(version: null), "INVALID_VERSION", "cli row2 delete version");
    await RejectPublish(store, source, ManifestJson(version: "1.2"), "INVALID_VERSION", "cli row2 numeric text");
    await RejectPublish(store, source, "{\"key\":\"demo/score\",\"version\":1.2,\"type\":\"lua-library\",\"luaDir\":\"src/lua\"}",
        "INVALID_VERSION", "cli row2 numeric json");
    await RejectPublish(store, source, ManifestJson(version: "01.2.0"), "INVALID_VERSION", "cli row2 leading zero");
    await RejectPublish(store, source, ManifestJson(key: "other/score"), "KEY_MISMATCH", "cli row2 changed key");
    await RejectPublish(store, source, ManifestJson(luaDir: "missing"), "LUA_DIR_MISSING", "cli row2 broken luaDir");

    var published = await Run(LocalHooks(store), "publish", source, "--key", Key);
    Check(published.Code == 0 && published.Out.Contains("version=1.2.0", StringComparison.Ordinal),
        "cli row2 legal publish", published.Err);
    var stored = File.ReadAllBytes(PackagePath(store, Version));
    var entries = Entries(stored);
    Check(entries.Count == 8 && entries.ContainsKey("superdepot.json") && entries.ContainsKey(".note") &&
          entries["superdepot.json"].SequenceEqual(File.ReadAllBytes(Path.Combine(source, "superdepot.json"))),
        "cli row4/5 directory keeps manifest, hidden file and original bytes");

    var repeat = await Run(LocalHooks(store), "publish", source, "--key", Key);
    Check(repeat.Code == 0 && repeat.Out.Contains("未覆盖", StringComparison.Ordinal) &&
          File.ReadAllBytes(PackagePath(store, Version)).SequenceEqual(stored),
        "cli row3 repeat publish", repeat.Out);

    var downloaded = Path.Combine(root, "downloaded");
    var got = await Run(LocalHooks(store), "get", Key, downloaded, "--version", Version);
    var files = Directory.GetFiles(downloaded, "*", SearchOption.AllDirectories)
        .Select(p => Path.GetRelativePath(downloaded, p).Replace('\\', '/'))
        .OrderBy(p => p, StringComparer.Ordinal).ToArray();
    var expected = Sample().Select(f => f.Path).OrderBy(p => p, StringComparer.Ordinal).ToArray();
    Check(got.Code == 0 && files.SequenceEqual(expected) &&
          File.Exists(Path.Combine(downloaded, "superdepot.json")) &&
          File.Exists(Path.Combine(downloaded, "README.md")) &&
          File.Exists(Path.Combine(downloaded, "src/lua/score/init.lua")),
        "cli row4 get extracts full package", got.Err + " " + string.Join(",", files));
    var imported = Path.Combine(root, "imported");
    var zipPath = Path.Combine(root, "for-import.zip");
    File.WriteAllBytes(zipPath, ZipOf(Sample()));
    var luaImport = await Run(null, "import", zipPath, imported);
    var luaFiles = Directory.GetFiles(imported, "*", SearchOption.AllDirectories)
        .Select(p => Path.GetRelativePath(imported, p).Replace('\\', '/'))
        .OrderBy(p => p, StringComparer.Ordinal).ToArray();
    Check(luaImport.Code == 0 && luaFiles.SequenceEqual(new[] { "score/init.lua", "score/rank.lua" }),
        "cli row4 import only lua files", luaImport.Err + " " + string.Join(",", luaFiles));

    var nextSource = Path.Combine(root, "next");
    WriteTree(nextSource, Sample("1.2.1", "return 9\n"));
    var nextStore = Path.Combine(root, "store2");
    Check((await Run(LocalHooks(nextStore), "register", Key, "--type", "lua-library")).Code == 0, "cli row5 register");
    Check((await Run(LocalHooks(nextStore), "publish", nextSource, "--key", Key)).Code == 0, "cli row5 publish directory");

    var zip = Path.Combine(root, "score.zip");
    File.WriteAllBytes(zip, ZipOf(Sample("1.2.1", "return 9\n")));
    var zipStore = Path.Combine(root, "store-zip");
    Check((await Run(LocalHooks(zipStore), "register", Key, "--type", "lua-library")).Code == 0, "cli row5 register zip");
    Check((await Run(LocalHooks(zipStore), "publish", zip, "--key", Key)).Code == 0, "cli row5 publish zip");

    var sdpk = Path.Combine(root, "score.sdpk");
    File.WriteAllBytes(sdpk, PackageCodec.ToStoredPackage(File.ReadAllBytes(zip)));
    var sdpkStore = Path.Combine(root, "store-sdpk");
    Check((await Run(LocalHooks(sdpkStore), "register", Key, "--type", "lua-library")).Code == 0, "cli row5 register sdpk");
    Check((await Run(LocalHooks(sdpkStore), "publish", sdpk, "--key", Key)).Code == 0, "cli row5 publish sdpk");
    Check(SameEntries(Entries(File.ReadAllBytes(PackagePath(nextStore, "1.2.1"))),
            Entries(File.ReadAllBytes(PackagePath(zipStore, "1.2.1")))) &&
          SameEntries(Entries(File.ReadAllBytes(PackagePath(zipStore, "1.2.1"))),
            Entries(File.ReadAllBytes(PackagePath(sdpkStore, "1.2.1")))),
        "cli row5 three inputs unpack equally");

    var danger = Path.Combine(root, "danger");
    WriteTree(danger, Sample());
    File.CreateSymbolicLink(Path.Combine(danger, "escape"), "/etc/hosts");
    var dangerStore = Path.Combine(root, "store-danger");
    Check((await Run(LocalHooks(dangerStore), "register", Key, "--type", "lua-library")).Code == 0, "cli row5 register danger");
    var rejected = await Run(LocalHooks(dangerStore), "publish", danger, "--key", Key);
    Check(rejected.Code == 1 && rejected.Err.Contains("INVALID_ENTRY", StringComparison.Ordinal) &&
          !File.Exists(PackagePath(dangerStore, Version)), "cli row5 symlink writes nothing", rejected.Err);

    var legacy = Path.Combine(root, "legacy");
    Directory.CreateDirectory(Path.Combine(legacy, "packages", "demo"));
    File.WriteAllBytes(Path.Combine(legacy, "packages", "demo", "score"), stored);
    Check((await Run(LocalHooks(legacy), "register", Key, "--type", "lua-library")).Code == 0,
        "cli old layout register");
    var legacyOut = Path.Combine(root, "legacy-out");
    var legacyGet = await Run(LocalHooks(legacy), "get", Key, legacyOut, "--version", Version);
    Check(legacyGet.Code == 1 &&
          (legacyGet.Err.Contains("INDEX_MISSING", StringComparison.Ordinal) ||
           legacyGet.Err.Contains("VERSION_UNAVAILABLE", StringComparison.Ordinal)) &&
          !Directory.Exists(legacyOut) && File.Exists(Path.Combine(legacy, "packages", "demo", "score")),
        "cli old versionless object is not an index", legacyGet.Err);

    var blocked = Path.Combine(root, "blocked");
    Directory.CreateDirectory(Path.Combine(blocked, "definitions", "demo"));
    File.WriteAllText(Path.Combine(blocked, "definitions", "demo", "score.json"),
        "{\"key\":\"demo/score\",\"type\":\"lua-library\"}");
    Directory.CreateDirectory(Path.Combine(blocked, "packages", "demo"));
    var legacyFile = Path.Combine(blocked, "packages", "demo", "score");
    File.WriteAllBytes(legacyFile, new byte[] { 1, 2, 3 });
    var blockedPublish = await Run(LocalHooks(blocked), "publish", Path.Combine(root, "score"), "--key", Key);
    Check(blockedPublish.Code == 1 && blockedPublish.Err.Contains("PACKAGE_WRITE_FAILED", StringComparison.Ordinal) &&
          File.ReadAllBytes(legacyFile).SequenceEqual(new byte[] { 1, 2, 3 }) &&
          !File.Exists(PackagePath(blocked, Version)),
        "cli old package file is kept and blocks the version path", blockedPublish.Err);

    var catalog = Path.Combine(root, "catalog-store");
    var emptyList = await Run(LocalHooks(catalog), "list-packages");
    Check(emptyList.Code == 0 && !emptyList.Out.Contains('\t'), "cli row7 empty package list", emptyList.Out);
    const string other = "demo/alpha";
    Check((await Run(LocalHooks(catalog), "register", other, "--type", "lua-library")).Code == 0, "cli row7 register B");
    Check((await Run(LocalHooks(catalog), "register", Key, "--type", "lua-library")).Code == 0, "cli row7 register A");
    var listed = await Run(LocalHooks(catalog), "list-packages");
    Check(listed.Code == 0 && listed.Out.Contains(other + "\tlua-library", StringComparison.Ordinal) &&
          listed.Out.Contains(Key + "\tlua-library", StringComparison.Ordinal),
        "cli row7 list packages", listed.Out);
    var status = await Run(LocalHooks(catalog), "registration", Key);
    Check(status.Code == 0 && status.Out.StartsWith("registered\tlua-library", StringComparison.Ordinal),
        "cli row7 registration", status.Out);
    var v1 = Path.Combine(root, "catalog-v1");
    WriteTree(v1, Sample("1.0.0"));
    var v2 = Path.Combine(root, "catalog-v2");
    WriteTree(v2, Sample("1.0.1", "return 2\n"));
    Check((await Run(LocalHooks(catalog), "publish", v1, "--key", Key)).Code == 0, "cli row7 publish 1.0.0");
    Check((await Run(LocalHooks(catalog), "publish", v2, "--key", Key)).Code == 0, "cli row7 publish 1.0.1");
    var versions = await Run(LocalHooks(catalog), "list-versions", Key);
    Check(versions.Code == 0 && versions.Out.Contains("1.0.0", StringComparison.Ordinal) &&
          versions.Out.Contains("1.0.1", StringComparison.Ordinal),
        "cli row7 list versions", versions.Out);
    var oldPackage = File.ReadAllBytes(PackagePath(catalog, "1.0.0"));
    var oldPackage101 = File.ReadAllBytes(PackagePath(catalog, "1.0.1"));
    Check((await Run(LocalHooks(catalog), "unregister", Key)).Code == 0, "cli row7 unregister");
    var afterList = await Run(LocalHooks(catalog), "list-packages");
    Check(afterList.Code == 0 && afterList.Out.Contains(other + "\tlua-library", StringComparison.Ordinal) &&
          !afterList.Out.Contains(Key + "\t", StringComparison.Ordinal),
        "cli row7 list after unregister", afterList.Out);
    var afterReg = await Run(LocalHooks(catalog), "registration", Key);
    Check(afterReg.Code == 0 && afterReg.Out.StartsWith("not-registered", StringComparison.Ordinal),
        "cli row7 registration after unregister", afterReg.Out);
    var afterVersions = await Run(LocalHooks(catalog), "list-versions", Key);
    Check(afterVersions.Code == 0 && afterVersions.Out.Contains("1.0.0", StringComparison.Ordinal) &&
          !File.Exists(PackagePath(catalog, "1.0.0")) &&
          !File.Exists(PackagePath(catalog, "1.0.1")) &&
          File.Exists(HistoryPackagePath(catalog, "1.0.0")) &&
          File.ReadAllBytes(HistoryPackagePath(catalog, "1.0.0")).SequenceEqual(oldPackage) &&
          File.ReadAllBytes(HistoryPackagePath(catalog, "1.0.1")).SequenceEqual(oldPackage101),
        "cli row7 public packages sealed after unregister", afterVersions.Out);
    var hist = Path.Combine(root, "hist-out");
    var blockedGet = await Run(LocalHooks(catalog), "get", Key, hist, "--version", "1.0.0");
    Check(blockedGet.Code == 1 && blockedGet.Err.Contains("NOT_REGISTERED", StringComparison.Ordinal) &&
          !Directory.Exists(hist),
        "cli row7 get blocked after unregister", blockedGet.Err);
    Check((await Run(LocalHooks(catalog), "register", Key, "--type", "lua-library")).Code == 0,
        "cli row7 re-register");
    Check(File.Exists(PackagePath(catalog, "1.0.0")) &&
          File.ReadAllBytes(PackagePath(catalog, "1.0.0")).SequenceEqual(oldPackage) &&
          !File.Exists(HistoryPackagePath(catalog, "1.0.0")),
        "cli row7 re-register restores sealed packages");
    var latest = Path.Combine(root, "latest-out");
    var latestGet = await Run(LocalHooks(catalog), "get", Key, latest);
    Check(latestGet.Code == 0 &&
          File.ReadAllText(Path.Combine(latest, "src/lua/score/init.lua")).Contains("return 2", StringComparison.Ordinal),
        "cli row7 get defaults to latest", latestGet.Err);
    Check((await Run(LocalHooks(catalog), "retract", Key, "--version", "1.0.1")).Code == 0,
        "cli row7 retract 1.0.1");
    var versionsAfterRetract = await Run(LocalHooks(catalog), "list-versions", Key);
    Check(versionsAfterRetract.Code == 0 && versionsAfterRetract.Out.Contains("1.0.0", StringComparison.Ordinal) &&
          !versionsAfterRetract.Out.Contains("1.0.1", StringComparison.Ordinal),
        "cli row7 list drops retracted version", versionsAfterRetract.Out);
    var retracted = Path.Combine(root, "retracted-out");
    Check((await Run(LocalHooks(catalog), "get", Key, retracted, "--version", "1.0.1")).Code == 1 &&
          !Directory.Exists(retracted),
        "cli row7 retracted version not downloadable");
    var fallback = Path.Combine(root, "fallback-out");
    var fallbackGet = await Run(LocalHooks(catalog), "get", Key, fallback, "--version", "latest");
    Check(fallbackGet.Code == 0 &&
          File.ReadAllText(Path.Combine(fallback, "src/lua/score/init.lua")).Contains("return 1", StringComparison.Ordinal),
        "cli row7 latest falls back after retract", fallbackGet.Err);
}

async Task RejectPublish(string store, string source, string manifest, string code, string name)
{
    var dir = Path.Combine(Path.GetDirectoryName(source)!, "bad-" + Guid.NewGuid().ToString("N"));
    WriteTree(dir, Sample());
    File.WriteAllBytes(Path.Combine(dir, "superdepot.json"), Encoding.UTF8.GetBytes(manifest));
    var before = File.Exists(PackagePath(store, Version)) ? File.ReadAllBytes(PackagePath(store, Version)) : null;
    var result = await Run(LocalHooks(store), "publish", dir, "--key", Key);
    var after = File.Exists(PackagePath(store, Version)) ? File.ReadAllBytes(PackagePath(store, Version)) : null;
    var unchanged = (before == null && after == null) ||
                    (before != null && after != null && before.SequenceEqual(after));
    Check(result.Code == 1 && result.Err.Contains(code, StringComparison.Ordinal) && unchanged, name, result.Err);
}

async Task RemoteMatrix()
{
    var rejectStore = new FakeR2();
    var storeOnGet = await Run(Hooks(rejectStore), "get", Key, Path.Combine(root, "store-reject"),
        "--version", Version, "--store", "./store", "--base-url", "https://files.test.local/");
    Check(storeOnGet.Code == 2 && storeOnGet.Err.Contains("--store 已移除", StringComparison.Ordinal) &&
          rejectStore.Hits.Count == 0,
        "cli rejects --store on get before request", storeOnGet.Err);
    var storeOnRegister = await Run(Hooks(rejectStore), "register", Key, "--type", "lua-library",
        "--store", "./store", "--config", WriteConfig(root, "AKIA_IGNORE", "secret-ignore-value-xxxx"));
    Check(storeOnRegister.Code == 2 && storeOnRegister.Err.Contains("--store 已移除", StringComparison.Ordinal) &&
          rejectStore.Hits.Count == 0,
        "cli rejects --store on register before request", storeOnRegister.Err);

    var noCreds = new FakeR2();
    var bare = await Run(Hooks(noCreds), "register", Key, "--type", "lua-library", "--base-url", "https://files.test.local/");
    Check(bare.Code == 2 && noCreds.Hits.Count == 0 && bare.Err.Contains("--config", StringComparison.Ordinal),
        "cli row6 no credentials send nothing", bare.Err);

    Environment.SetEnvironmentVariable("AWS_ACCESS_KEY_ID", "from-env-access");
    Environment.SetEnvironmentVariable("AWS_SECRET_ACCESS_KEY", "from-env-secret-should-never-be-used");
    try
    {
        var envSite = new FakeR2();
        var env = await Run(Hooks(envSite), "publish", Path.Combine(root, "score"), "--key", Key,
            "--base-url", "https://files.test.local/");
        Check(env.Code == 2 && envSite.PutCount == 0 && envSite.Hits.All(h =>
                h.Authorization == null || !h.Authorization.Contains("from-env", StringComparison.OrdinalIgnoreCase)),
            "cli row6 environment variables send no write", env.Err);
    }
    finally
    {
        Environment.SetEnvironmentVariable("AWS_ACCESS_KEY_ID", null);
        Environment.SetEnvironmentVariable("AWS_SECRET_ACCESS_KEY", null);
    }

    var secret = "super-secret-value-WRONG-0001";
    var wrongSite = new FakeR2 { DenyAccessKey = "AKIA_WRONG", DenyBody = "InvalidAccessKeyId " + secret };
    var wrongConfig = WriteConfig(root, "AKIA_WRONG", secret);
    var wrong = await Run(Hooks(wrongSite), "register", Key, "--type", "lua-library", "--config", wrongConfig,
        "--base-url", "https://files.test.local/");
    Check(wrong.Code == 1 && wrong.Err.Contains("403", StringComparison.Ordinal) &&
          wrong.Err.Contains("写权限", StringComparison.Ordinal) &&
          !wrong.Err.Contains(secret, StringComparison.Ordinal) && !wrong.Out.Contains(secret, StringComparison.Ordinal),
        "cli row6 wrong credentials redacted", wrong.Err);

    var site = new FakeR2 { PublicPrefix = "cdn" };
    var config = WriteConfig(root, "AKIA_OK", "rw-secret-value-bbbbbbbb");
    var hooks = Hooks(site);
    var reg = await Run(hooks, "register", Key, "--type", "lua-library", "--config", config,
        "--base-url", "https://files.test.local/cdn");
    var pub = await Run(hooks, "publish", Path.Combine(root, "score"), "--key", Key, "--config", config,
        "--base-url", "https://files.test.local/cdn");
    Check(reg.Code == 0 && pub.Code == 0 &&
          site.Hits.Where(h => h.Method == "GET").All(h => h.Uri.Host == "files.test.local" &&
              h.Uri.AbsolutePath.StartsWith("/cdn/", StringComparison.Ordinal) &&
              !h.Uri.AbsolutePath.Contains("demo-bucket", StringComparison.Ordinal) &&
              string.IsNullOrEmpty(h.Authorization)) &&
          site.Hits.Where(h => h.Method == "PUT").All(h => h.Uri.Host == "r2.test.local") &&
          site.Hits.Where(h => h.Method == "PUT" && !h.Uri.AbsolutePath.Contains("/catalog/", StringComparison.Ordinal))
              .All(h => h.IfNoneMatch != null && h.IfNoneMatch.Contains('*') &&
                  h.Authorization != null && h.Authorization.Contains("if-none-match", StringComparison.Ordinal)) &&
          site.Hits.Where(h => h.Method == "PUT" && h.Uri.AbsolutePath.Contains("/catalog/", StringComparison.Ordinal))
              .All(h => h.IfNoneMatch == null && h.Authorization != null &&
                  !h.Authorization.Contains("if-none-match", StringComparison.Ordinal)),
        "cli row6 anonymous reads and conditional writes", reg.Err + pub.Err);

    var noCredUnregister = await Run(Hooks(new FakeR2()), "unregister", Key,
        "--base-url", "https://files.test.local/");
    Check(noCredUnregister.Code == 2 && noCredUnregister.Err.Contains("--config", StringComparison.Ordinal),
        "cli row7 unregister requires write store", noCredUnregister.Err);

    var remoteOut = Path.Combine(root, "remote-out");
    var pull = await Run(hooks, "get", Key, remoteOut, "--version", Version, "--base-url", "https://files.test.local/cdn");
    Check(pull.Code == 0 && File.Exists(Path.Combine(remoteOut, "superdepot.json")) &&
          File.Exists(Path.Combine(remoteOut, "src/lua/score/init.lua")) &&
          !pull.Out.Contains("rw-secret-value", StringComparison.Ordinal) &&
          !pull.Out.Contains("公开读取", StringComparison.Ordinal) &&
          !pull.Out.Contains("superdepot-files.ra3superwb.com", StringComparison.Ordinal),
        "cli row6 get without config or public-read banner", pull.Out + pull.Err);

    var timeoutSite = new FakeR2 { CancelDefinitionRead = true };
    var timeout = await Run(Hooks(timeoutSite), "publish", Path.Combine(root, "score"), "--key", Key,
        "--config", config, "--base-url", "https://files.test.local/");
    Check(timeout.Code == 1 && timeout.Err.Contains("DEFINITION_READ_FAILED", StringComparison.Ordinal) &&
          timeoutSite.PutCount == 0, "cli row3 definition timeout", timeout.Err);

    var packageSite = new FakeR2 { FailPackageWrite = true };
    Check((await Run(Hooks(packageSite), "register", Key, "--type", "lua-library", "--config", config,
        "--base-url", "https://files.test.local/")).Code == 0, "cli row4 remote register");
    var packageFail = await Run(Hooks(packageSite), "publish", Path.Combine(root, "score"), "--key", Key,
        "--config", config, "--base-url", "https://files.test.local/");
    Check(packageFail.Code == 1 && packageFail.Err.Contains("PACKAGE_WRITE_FAILED", StringComparison.Ordinal) &&
          !packageSite.Objects.ContainsKey(PackageIdentity.IndexObject(Key, Version)),
        "cli row4 package write failure", packageFail.Err);

    var indexSite = new FakeR2 { FailIndexWrite = true };
    await Run(Hooks(indexSite), "register", Key, "--type", "lua-library", "--config", config,
        "--base-url", "https://files.test.local/");
    var indexFail = await Run(Hooks(indexSite), "publish", Path.Combine(root, "score"), "--key", Key,
        "--config", config, "--base-url", "https://files.test.local/");
    var tamperedOut = Path.Combine(root, "tampered");
    Check(indexFail.Code == 1 && indexFail.Err.Contains("INDEX_WRITE_FAILED", StringComparison.Ordinal) &&
          indexSite.Objects.ContainsKey(PackageIdentity.PackageObject(Key, Version)),
        "cli row4 index failure", indexFail.Err);
    indexSite.FailIndexWrite = false;
    var healed = await Run(Hooks(indexSite), "publish", Path.Combine(root, "score"), "--key", Key,
        "--config", config, "--base-url", "https://files.test.local/");
    Check(healed.Code == 0 && indexSite.Objects.ContainsKey(PackageIdentity.IndexObject(Key, Version)),
        "cli row4 retry writes missing index", healed.Err);
    var packageKey = PackageIdentity.PackageObject(Key, Version);
    var mutated = indexSite.Objects[packageKey].ToArray();
    mutated[mutated.Length / 2] ^= 0x5a;
    indexSite.Objects[packageKey] = mutated;
    var tamper = await Run(Hooks(indexSite), "get", Key, tamperedOut, "--version", Version,
        "--base-url", "https://files.test.local/");
    Check(tamper.Code == 1 && tamper.Err.Contains("DIGEST_MISMATCH", StringComparison.Ordinal) &&
          !Directory.Exists(tamperedOut), "cli row4 tampered import writes nothing", tamper.Err);

    var defaults = new FakeR2();
    var defaultRead = await Run(Hooks(defaults), "get", Key, Path.Combine(root, "default-out"), "--version", Version);
    Check(defaultRead.Code == 1 && defaults.Hits.Count > 0 &&
          defaults.Hits[0].Uri.Host == "superdepot-files.ra3superwb.com" &&
          string.IsNullOrEmpty(defaults.Hits[0].Authorization) && defaults.PutCount == 0,
        "cli row6 default public base", defaultRead.Err + " " + defaults.Hits.FirstOrDefault()?.Uri);

    var replaced = new FakeR2();
    var replacedRead = await Run(Hooks(replaced), "get", Key, Path.Combine(root, "replaced-out"),
        "--version", Version, "--base-url", "https://files.example.test/mirror");
    Check(replacedRead.Code == 1 && replaced.Hits.Count > 0 &&
          replaced.Hits[0].Uri.Host == "files.example.test" &&
          replaced.Hits[0].Uri.AbsolutePath.StartsWith("/mirror/", StringComparison.Ordinal) &&
          string.IsNullOrEmpty(replaced.Hits[0].Authorization),
        "cli row6 replaced public base", replaced.Hits.FirstOrDefault()?.Uri.ToString() ?? "");
}

static async Task<(int Code, string Out, string Err)> Run(CliHooks? hooks, params string[] args)
{
    var output = new StringWriter();
    var error = new StringWriter();
    var previousOut = Console.Out;
    var previousErr = Console.Error;
    Console.SetOut(output);
    Console.SetError(error);
    try
    {
        var code = await CliApp.RunAsync(args, hooks);
        return (code, output.ToString(), error.ToString());
    }
    finally
    {
        Console.SetOut(previousOut);
        Console.SetError(previousErr);
    }
}

static CliHooks Hooks(FakeR2 handler) => new() { Handler = handler };

static CliHooks LocalHooks(string storeRoot) => new() { Store = new LocalPackageStore(storeRoot) };

static string PackagePath(string store, string version) =>
    Path.Combine(store, "packages", "demo", "score", version);

static string HistoryPackagePath(string store, string version) =>
    Path.Combine(store, "history", "packages", "demo", "score", version);

static string WriteConfig(string root, string accessKey, string secret)
{
    var path = Path.Combine(root, "r2-" + accessKey + ".json");
    File.WriteAllText(path,
        "{\"accountId\":\"acct\",\"accessKeyId\":\"" + accessKey + "\",\"secretAccessKey\":\"" + secret +
        "\",\"bucket\":\"demo-bucket\",\"endpoint\":\"https://r2.test.local/\",\"region\":\"auto\"}");
    return path;
}

static (string Path, byte[] Bytes)[] Sample(string version = Version, string lua = "return 1\n") => new[]
{
    ("superdepot.json", Encoding.UTF8.GetBytes(ManifestJson(version: version))),
    ("README.md", Encoding.UTF8.GetBytes("readme\n")),
    ("LICENSE", Encoding.UTF8.GetBytes("mit\n")),
    ("docs/api.md", Encoding.UTF8.GetBytes("api\n")),
    ("examples/demo.lua", Encoding.UTF8.GetBytes("print('ex')\n")),
    ("src/lua/score/init.lua", Encoding.UTF8.GetBytes(lua)),
    ("src/lua/score/rank.lua", Encoding.UTF8.GetBytes("return 2\n")),
    (".note", Encoding.UTF8.GetBytes("kept"))
};

static string ManifestJson(string? version = Version, string key = Key, string luaDir = "src/lua")
{
    var fields = new List<string> { "\"key\":\"" + key + "\"" };
    if (version != null) fields.Add("\"version\":\"" + version + "\"");
    fields.Add("\"type\":\"lua-library\"");
    fields.Add("\"luaDir\":\"" + luaDir + "\"");
    return "{" + string.Join(",", fields) + "}";
}

static void WriteTree(string root, IEnumerable<(string Path, byte[] Bytes)> files)
{
    foreach (var file in files)
    {
        var full = Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, file.Bytes);
    }
}

static byte[] ZipOf(IEnumerable<(string Path, byte[] Bytes)> files)
{
    using var buffer = new MemoryStream();
    using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
    {
        foreach (var file in files)
        {
            var entry = zip.CreateEntry(file.Path, CompressionLevel.NoCompression);
            using var stream = entry.Open();
            stream.Write(file.Bytes);
        }
    }
    return buffer.ToArray();
}

static Dictionary<string, byte[]> Entries(byte[] package)
{
    using var zip = new ZipArchive(new MemoryStream(PackageCodec.OpenZip(package)), ZipArchiveMode.Read);
    var map = new Dictionary<string, byte[]>(StringComparer.Ordinal);
    foreach (var entry in zip.Entries)
    {
        if (entry.FullName.EndsWith('/')) continue;
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        map[entry.FullName] = buffer.ToArray();
    }
    return map;
}

static bool SameEntries(Dictionary<string, byte[]> left, Dictionary<string, byte[]> right) =>
    left.Count == right.Count && left.All(pair =>
        right.TryGetValue(pair.Key, out var bytes) && bytes.SequenceEqual(pair.Value));

static string Temp() =>
    Directory.CreateDirectory(Path.Combine(Path.GetFullPath("."), "superdepot-cli-" + Guid.NewGuid().ToString("N"))).FullName;

sealed record Hit(string Method, Uri Uri, string? Authorization, string? IfNoneMatch);

sealed class FakeR2 : HttpMessageHandler
{
    public string PublicPrefix = "";
    public readonly Dictionary<string, byte[]> Objects = new(StringComparer.Ordinal);
    public readonly List<Hit> Hits = new();
    public string? DenyAccessKey;
    public string DenyBody = "";
    public bool CancelDefinitionRead;
    public bool FailPackageWrite;
    public bool FailIndexWrite;
    public int PutCount => Hits.Count(h => h.Method == "PUT");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content == null
            ? Array.Empty<byte>()
            : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var authorization = request.Headers.TryGetValues("Authorization", out var auth) ? string.Join(",", auth) : null;
        var ifNone = request.Headers.TryGetValues("If-None-Match", out var match) ? string.Join(",", match) : null;
        var uri = request.RequestUri ?? throw new InvalidOperationException("missing uri");
        Hits.Add(new Hit(request.Method.Method, uri, authorization, ifNone));
        if (request.Method == HttpMethod.Get &&
            (!string.IsNullOrEmpty(authorization) || request.Headers.Contains("x-amz-date")))
            return Text(HttpStatusCode.InternalServerError, "unexpected authorization");
        if (!TryKey(uri, out var key, out var write))
            return Text(HttpStatusCode.NotFound, "");
        if (request.Method == HttpMethod.Get)
        {
            if (CancelDefinitionRead && key.StartsWith("definitions/", StringComparison.Ordinal))
                throw new TaskCanceledException("timeout");
            return Objects.TryGetValue(key, out var data)
                ? Bytes(HttpStatusCode.OK, data)
                : Text(HttpStatusCode.NotFound, "");
        }
        if (request.Method == HttpMethod.Delete)
        {
            if (!write) return Text(HttpStatusCode.MethodNotAllowed, "");
            if (DenyAccessKey != null && authorization != null &&
                authorization.Contains(DenyAccessKey, StringComparison.Ordinal))
                return Text(HttpStatusCode.Forbidden, DenyBody);
            return Objects.Remove(key)
                ? Text(HttpStatusCode.NoContent, "")
                : Text(HttpStatusCode.NotFound, "");
        }
        if (request.Method != HttpMethod.Put || !write)
            return Text(HttpStatusCode.MethodNotAllowed, "");
        bool createOnly = ifNone != null && ifNone.Contains('*');
        if (DenyAccessKey != null && authorization != null && authorization.Contains(DenyAccessKey, StringComparison.Ordinal))
            return Text(HttpStatusCode.Forbidden, DenyBody);
        if (FailPackageWrite && key.StartsWith("packages/", StringComparison.Ordinal))
            return Text(HttpStatusCode.InternalServerError, "package write failed");
        if (FailIndexWrite && key.StartsWith("index/", StringComparison.Ordinal))
            return Text(HttpStatusCode.InternalServerError, "index write failed");
        if (createOnly && Objects.ContainsKey(key))
            return Text(HttpStatusCode.PreconditionFailed, "exists");
        Objects[key] = body.ToArray();
        return Text(HttpStatusCode.OK, "");
    }

    bool TryKey(Uri uri, out string key, out bool write)
    {
        key = "";
        write = uri.Host.Equals("r2.test.local", StringComparison.OrdinalIgnoreCase);
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (write)
        {
            const string prefix = "/demo-bucket/";
            if (!path.StartsWith(prefix, StringComparison.Ordinal)) return false;
            key = path[prefix.Length..];
            return key.Length > 0;
        }
        if (PublicPrefix.Length == 0)
        {
            key = path.TrimStart('/');
            return uri.Host.Length > 0;
        }
        var pub = "/" + PublicPrefix.Trim('/');
        if (!path.StartsWith(pub + "/", StringComparison.Ordinal)) return false;
        key = path[(pub.Length + 1)..];
        return true;
    }

    static HttpResponseMessage Text(HttpStatusCode status, string text) =>
        Bytes(status, Encoding.UTF8.GetBytes(text));

    static HttpResponseMessage Bytes(HttpStatusCode status, byte[] body) =>
        new(status) { Content = new ByteArrayContent(body) };
}
