using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Config;
using DxCore.Modules;
using DxCore.Xiumi;
using Microsoft.Playwright;
using Xunit;

namespace DxCore.Tests;

public class XiumiWorkflowTests
{
    private sealed class MemoryConfig(JsonObject initial) : IConfigStore
    {
        private JsonObject _config = initial.DeepClone().AsObject();
        public string AppDir => Path.GetTempPath();
        public JsonObject Load() => _config.DeepClone().AsObject();
        public void Save(JsonObject data) => _config = data.DeepClone().AsObject();
    }

    private sealed class LocalBrowserFactAttribute : FactAttribute
    {
        public LocalBrowserFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("DXB_XIUMI_BROWSER_TEST") != "1")
                Skip = "Requires local Edge/Chromium; set DXB_XIUMI_BROWSER_TEST=1 to run the intercepted fixture.";
        }
    }

    [Theory]
    [InlineData("https://xiumi.us/studio/v5#/paper/for/123", true)]
    [InlineData("https://xiumi.us/studio/v5#/paper/for/123/cube/0", true)]
    [InlineData("https://xiumi.us/studio/v5#/paper/for/123/cube/0?from=list", true)]
    [InlineData("https://xiumi.us/studio/v5#/paper/for/123/other", false)]
    [InlineData("https://xiumi.us/studio/v5#/paper", false)]
    [InlineData("https://xiumi.us.example.com/studio/v5#/paper/for/123", false)]
    [InlineData("https://other.example/?site=xiumi.us/studio/v5#/paper/for/123", false)]
    [InlineData("http://xiumi.us/studio/v5#/paper/for/123", false)]
    public void OnlyRealEditorAddressIsAccepted(string url, bool accepted)
        => Assert.Equal(accepted, XiumiWorkflow.IsEditor(url));

    [Fact]
    public void PortalAddressNormalizesWithoutRetainingLoginTokens()
    {
        Assert.Equal("https://demo.webportal.top/portal.jsp", XiumiWorkflow.PortalUrl("demo.webportal.top/?loginToken=example"));
        Assert.Throws<RpcException>(() => XiumiWorkflow.PortalUrl("https://webportal.top.evil.example"));
        Assert.Throws<RpcException>(() => XiumiWorkflow.PortalUrl("http://demo.webportal.top"));
        Assert.Throws<RpcException>(() => XiumiWorkflow.PortalUrl("https://user@demo.webportal.top"));
    }

    [Fact]
    public void UpgradeFromVersionFiveAddsOnlyArticlePreferences()
    {
        var cfg = ConfigSchema.Defaults();
        cfg.Remove("xiumi");
        cfg[ConfigMigration.VersionKey] = 5;
        cfg["business"]!["host"] = "example.test";
        ConfigMigration.Upgrade(cfg, out var from);
        Assert.Equal(5, from);
        Assert.Equal(ConfigSchema.Version, ConfigMigration.VersionOf(cfg));
        Assert.Equal("example.test", cfg["business"]!["host"]!.GetValue<string>());
        Assert.Equal("", cfg["xiumi"]!["portal"]!.GetValue<string>());
        Assert.Empty(ConfigSchema.Validate(cfg));
    }

    [Fact]
    public void UpgradeFromVersionSixKeepsSyncPreferencesAndAddsCredentialFields()
    {
        var cfg = ConfigSchema.Defaults();
        cfg["xiumi"] = new JsonObject
        {
            ["portal"] = "https://demo.webportal.top/portal.jsp",
            ["account"] = "目标公众号",
            ["category"] = "2026年活动",
        };
        cfg[ConfigMigration.VersionKey] = 6;
        ConfigMigration.Upgrade(cfg, out var from);
        Assert.Equal(6, from);
        Assert.Equal(ConfigSchema.Version, ConfigMigration.VersionOf(cfg));
        Assert.Equal("目标公众号", cfg["xiumi"]!["account"]!.GetValue<string>());
        Assert.Equal("", cfg["xiumi"]!["portalUsername"]!.GetValue<string>());
        Assert.Equal("", cfg["xiumi"]!["portalPassword"]!.GetValue<string>());
        Assert.Equal("zh", cfg["xiumi"]!["portalLang"]!.GetValue<string>());
        Assert.False(cfg["xiumi"]!["headless"]!.GetValue<bool>());
        Assert.Empty(cfg["xiumi"]!["accounts"]!.AsArray());
        var migrated = Assert.Single(cfg["xiumi"]!["portalAccounts"]!.AsArray());
        Assert.Equal("默认网站", migrated!["label"]!.GetValue<string>());
        Assert.Equal("https://demo.webportal.top/portal.jsp", migrated["portal"]!.GetValue<string>());
        Assert.Equal("2026年活动", migrated["category"]!.GetValue<string>());
        Assert.Empty(ConfigSchema.Validate(cfg));
    }

    [Fact]
    public void UpgradeFromVersionSevenMigratesSinglePortalAccountAndKeepsEncryptedPassword()
    {
        var encrypted = Store.Encrypt("legacy-portal-pass");
        var cfg = ConfigSchema.Defaults();
        cfg["xiumi"] = new JsonObject
        {
            ["portal"] = "legacy.webportal.top",
            ["account"] = "旧公众号",
            ["category"] = "旧分类",
            ["portalUsername"] = "legacy-user",
            ["portalPassword"] = encrypted,
            ["portalLang"] = "en",
            ["headless"] = true,
            ["accounts"] = new JsonArray(),
        };
        cfg[ConfigMigration.VersionKey] = 7;
        ConfigMigration.Upgrade(cfg, out var from);
        Assert.Equal(7, from);
        Assert.Equal(8, ConfigMigration.VersionOf(cfg));
        var account = Assert.Single(cfg["xiumi"]!["portalAccounts"]!.AsArray())!;
        Assert.Equal("legacy-user", account["label"]!.GetValue<string>());
        Assert.Equal("legacy.webportal.top", account["portal"]!.GetValue<string>());
        Assert.Equal("legacy-user", account["username"]!.GetValue<string>());
        Assert.Equal(encrypted, account["password"]!.GetValue<string>());
        Assert.True(account["enabled"]!.GetValue<bool>());
        Assert.Equal("en", account["lang"]!.GetValue<string>());
        Assert.Equal("旧公众号", account["account"]!.GetValue<string>());
        Assert.Equal("旧分类", account["category"]!.GetValue<string>());
        Assert.Equal(encrypted, cfg["xiumi"]!["portalPassword"]!.GetValue<string>());
        ConfigMigration.Upgrade(cfg, out _);
        Assert.Single(cfg["xiumi"]!["portalAccounts"]!.AsArray());
        Assert.Empty(ConfigSchema.Validate(cfg));
    }

    [Fact]
    public void XiumiSettingsEncryptSecretsAndKeepExistingPasswords()
    {
        var store = new MemoryConfig(ConfigSchema.Defaults());
        var module = new XiumiModule(store, null!, null!);
        var saved = module.Save(new XiumiSaveRequest("demo.webportal.top/?loginToken=abc", "目标公众号", "2026年活动",
            "portal-user", "portal-pass", "en", true,
            [
                new XiumiAccountInput("主号", "writer@example.com", true, "xiumi-pass"),
                new XiumiAccountInput("二号", "second@example.com", false, ""),
            ]));
        Assert.Equal("https://demo.webportal.top/portal.jsp", saved.Portal);
        Assert.True(saved.PortalPasswordSet);
        Assert.Equal("portal-user", saved.PortalUsername);
        Assert.Equal("en", saved.PortalLang);
        Assert.True(saved.Headless);
        Assert.Equal(2, saved.Accounts!.Count);
        Assert.True(saved.Accounts[0].PasswordSet);
        Assert.False(saved.Accounts[1].PasswordSet);

        var raw = store.Load()["xiumi"]!;
        Assert.NotEqual("portal-pass", raw["portalPassword"]!.GetValue<string>());
        Assert.Equal("portal-pass", Store.Decrypt(raw["portalPassword"]!.GetValue<string>()));
        var rawAccounts = raw["accounts"]!.AsArray();
        Assert.NotEqual("xiumi-pass", rawAccounts[0]!["password"]!.GetValue<string>());
        Assert.Equal("xiumi-pass", Store.Decrypt(rawAccounts[0]!["password"]!.GetValue<string>()));
        Assert.Equal("", rawAccounts[1]!["password"]!.GetValue<string>());
        var read = module.Read();
        Assert.True(read.PortalPasswordSet);
        Assert.Equal(2, read.Accounts!.Count);
        var legacyPortalAccount = Assert.Single(read.PortalAccounts!);
        Assert.Equal("portal-user", legacyPortalAccount.Username);
        Assert.Equal("en", legacyPortalAccount.Lang);
        Assert.True(legacyPortalAccount.PasswordSet);

        var again = module.Save(new XiumiSaveRequest("https://demo.webportal.top/portal.jsp", "目标公众号", "2026年活动",
            "portal-user", "", "zh", false,
            [
                new XiumiAccountInput("主号", "writer@example.com", true, ""),
                new XiumiAccountInput("二号", "second@example.com", false, ""),
            ]));
        raw = store.Load()["xiumi"]!;
        Assert.Equal("portal-pass", Store.Decrypt(raw["portalPassword"]!.GetValue<string>()));
        Assert.Equal("xiumi-pass", Store.Decrypt(raw["accounts"]![0]!["password"]!.GetValue<string>()));
        Assert.False(again.Headless);
        Assert.Equal("zh", again.PortalLang);
    }

    [Fact]
    public void PortalAccountsEncryptPerAccountSecretsAndKeepIndependentSettings()
    {
        var store = new MemoryConfig(ConfigSchema.Defaults());
        var module = new XiumiModule(store, null!, null!);
        var saved = module.Save(new XiumiSaveRequest(null, null, null,
            Headless: true,
            Accounts: [new XiumiAccountInput("秀米主号", "writer@example.com", true, "xiumi-pass")],
            PortalAccounts:
            [
                new PortalAccountInput("中文站", "https://zh.webportal.top/portal.jsp?loginToken=x",
                    "zh-user", true, "zh-pass", "zh", "中文公众号", "2026年活动"),
                new PortalAccountInput("英文站", "en.webportal.top", "en-user", true, "en-pass", "en",
                    "英文公众号", "Eventin 2026"),
                new PortalAccountInput("停用站", "off.webportal.top", "off-user", false, "", "zh", "备用公众号", ""),
            ]));
        Assert.Equal(3, saved.PortalAccounts!.Count);
        Assert.Equal("https://zh.webportal.top/portal.jsp", saved.PortalAccounts[0].Portal);
        Assert.Equal("en", saved.PortalAccounts[1].Lang);
        Assert.Equal("Eventin 2026", saved.PortalAccounts[1].Category);
        Assert.True(saved.PortalAccounts[0].PasswordSet);
        Assert.True(saved.PortalAccounts[1].PasswordSet);
        Assert.False(saved.PortalAccounts[2].PasswordSet);
        Assert.Equal("zh-user", saved.PortalUsername);
        Assert.Equal("中文公众号", saved.Account);
        Assert.Equal("2026年活动", saved.Category);

        var xiumi = store.Load()["xiumi"]!.AsObject();
        var rawAccounts = xiumi["portalAccounts"]!.AsArray();
        Assert.Equal(3, rawAccounts.Count);
        Assert.NotEqual("zh-pass", rawAccounts[0]!["password"]!.GetValue<string>());
        Assert.Equal("zh-pass", Store.Decrypt(rawAccounts[0]!["password"]!.GetValue<string>()));
        Assert.Equal("en-pass", Store.Decrypt(rawAccounts[1]!["password"]!.GetValue<string>()));
        Assert.Equal("", rawAccounts[2]!["password"]!.GetValue<string>());
        Assert.DoesNotContain("zh-pass", xiumi.ToJsonString());
        Assert.DoesNotContain("en-pass", xiumi.ToJsonString());

        var again = module.Save(new XiumiSaveRequest(null, null, null,
            Headless: false,
            Accounts: [new XiumiAccountInput("秀米主号", "writer@example.com", true, "")],
            PortalAccounts:
            [
                new PortalAccountInput("中文站改", "zh.webportal.top", "zh-user", true, "", "zh",
                    "中文公众号", "新分类"),
                new PortalAccountInput("英文站", "en.webportal.top", "en-user", true, "", "en",
                    "英文公众号", "Eventin 2026"),
            ]));
        Assert.Equal(2, again.PortalAccounts!.Count);
        Assert.Equal("中文站改", again.PortalAccounts[0].Label);
        Assert.Equal("新分类", again.PortalAccounts[0].Category);
        Assert.True(again.PortalAccounts[0].PasswordSet);
        Assert.True(again.PortalAccounts[1].PasswordSet);
        var updated = store.Load()["xiumi"]!.AsObject();
        Assert.Equal("zh-pass", Store.Decrypt(updated["portalAccounts"]![0]!["password"]!.GetValue<string>()));
        Assert.Equal("en-pass", Store.Decrypt(updated["portalAccounts"]![1]!["password"]!.GetValue<string>()));
        Assert.Equal("zh-user", updated["portalUsername"]!.GetValue<string>());
        Assert.Equal("新分类", updated["category"]!.GetValue<string>());

        var invalidPortal = Assert.Throws<RpcException>(() => module.Save(new XiumiSaveRequest(null, null, null,
            PortalAccounts: [new PortalAccountInput("坏站", "https://evil.example", "u", true, "p", "zh", "", "")])));
        Assert.Contains("webportal.top", invalidPortal.Message);
        var duplicate = Assert.Throws<RpcException>(() => module.Save(new XiumiSaveRequest(null, null, null,
            PortalAccounts:
            [
                new PortalAccountInput("同一备注", "dup.webportal.top", "same", true, "p", "zh", "", ""),
                new PortalAccountInput("同一备注", "https://dup.webportal.top/portal.jsp", "same", true, "p", "zh", "", ""),
            ])));
        Assert.Contains("重复", duplicate.Message);
        var badLang = Assert.Throws<RpcException>(() => module.Save(new XiumiSaveRequest(null, null, null,
            PortalAccounts: [new PortalAccountInput("A", "lang.webportal.top", "u", true, "p", "fr", "", "")])));
        Assert.Contains("zh 或 en", badLang.Message);
    }

    [Fact]
    public void PortalAccountsAllowSameLoginWithDifferentLabelAndKeepPasswordForCopy()
    {
        var store = new MemoryConfig(ConfigSchema.Defaults());
        var module = new XiumiModule(store, null!, null!);
        module.Save(new XiumiSaveRequest(null, null, null,
            PortalAccounts:
            [
                new PortalAccountInput("集团账号", "demo.webportal.top", "ustfg", true, "portal-pass", "zh",
                    "大星网络", "2026年活动"),
            ]));
        var copied = module.Save(new XiumiSaveRequest(null, null, null,
            PortalAccounts:
            [
                new PortalAccountInput("集团账号", "demo.webportal.top", "ustfg", true, "", "zh",
                    "大星网络", "2026年活动"),
                new PortalAccountInput("集团账号 副本", "demo.webportal.top", "ustfg", true, "", "zh",
                    "大星网络", "2026年活动"),
            ]));
        Assert.Equal(2, copied.PortalAccounts!.Count);
        Assert.Equal("集团账号 副本", copied.PortalAccounts[1].Label);
        Assert.True(copied.PortalAccounts[0].PasswordSet);
        Assert.True(copied.PortalAccounts[1].PasswordSet);
        var raw = store.Load()["xiumi"]!["portalAccounts"]!.AsArray();
        Assert.Equal("portal-pass", Store.Decrypt(raw[0]!["password"]!.GetValue<string>()));
        Assert.Equal("portal-pass", Store.Decrypt(raw[1]!["password"]!.GetValue<string>()));
        Assert.Throws<RpcException>(() => module.Save(new XiumiSaveRequest(null, null, null,
            PortalAccounts:
            [
                new PortalAccountInput("集团账号 副本", "demo.webportal.top", "ustfg", true, "", "zh", "", ""),
                new PortalAccountInput("集团账号 副本", "https://demo.webportal.top/portal.jsp", "ustfg", true, "", "zh", "", ""),
            ])));
    }

    [Fact]
    public void XiumiSettingsExportImportRoundTripsAndCanOmitSecrets()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dx-xiumi-transfer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new MemoryConfig(ConfigSchema.Defaults());
            var module = new XiumiModule(store, null!, null!);
            module.Save(new XiumiSaveRequest(null, null, null,
                Headless: true,
                Accounts:
                [
                    new XiumiAccountInput("主号", "writer@example.com", true, "xiumi-pass"),
                    new XiumiAccountInput("停用号", "second@example.com", false, ""),
                ],
                PortalAccounts:
                [
                    new PortalAccountInput("集团账号", "zh.webportal.top", "zh-user", true, "portal-pass", "en",
                        "大星网络", "2026年活动"),
                ]));

            var withSecrets = Path.Combine(dir, "with-secrets.json");
            var exported = module.Export(new XiumiTransferRequest(withSecrets, true));
            Assert.True(exported.IncludesSecrets);
            Assert.Equal(2, exported.Accounts);
            Assert.Equal(1, exported.PortalAccounts);
            Assert.True(exported.Bytes > 0);
            var rawText = File.ReadAllText(withSecrets);
            Assert.Contains("xiumi-pass", rawText);
            Assert.Contains("portal-pass", rawText);
            var preview = module.PreviewImport(new XiumiTransferRequest(withSecrets));
            Assert.True(preview.IncludesSecrets);
            Assert.Equal(2, preview.Accounts);
            Assert.Equal(1, preview.PortalAccounts);
            Assert.Equal(1, preview.MissingPasswords);
            Assert.NotNull(preview.Warnings);

            var store2 = new MemoryConfig(ConfigSchema.Defaults());
            var module2 = new XiumiModule(store2, null!, null!);
            var imported = module2.Import(new XiumiTransferRequest(withSecrets));
            Assert.Contains("已导入 2 个秀米账号、1 个网站后台账号", imported.Message);
            Assert.True(imported.Headless);
            Assert.Equal("en", imported.PortalLang);
            Assert.Equal("大星网络", imported.PortalAccounts![0].Account);
            Assert.Equal("2026年活动", imported.PortalAccounts[0].Category);
            Assert.True(imported.Accounts![0].PasswordSet);
            Assert.True(imported.PortalAccounts[0].PasswordSet);
            var raw2 = store2.Load()["xiumi"]!;
            Assert.DoesNotContain("xiumi-pass", raw2.ToJsonString());
            Assert.DoesNotContain("portal-pass", raw2.ToJsonString());
            Assert.Equal("xiumi-pass", Store.Decrypt(raw2["accounts"]![0]!["password"]!.GetValue<string>()));
            Assert.Equal("portal-pass", Store.Decrypt(raw2["portalAccounts"]![0]!["password"]!.GetValue<string>()));

            var withoutSecrets = Path.Combine(dir, "without-secrets.json");
            var exportedPlain = module.Export(new XiumiTransferRequest(withoutSecrets, false));
            Assert.False(exportedPlain.IncludesSecrets);
            var noSecretText = File.ReadAllText(withoutSecrets);
            Assert.DoesNotContain("xiumi-pass", noSecretText);
            Assert.DoesNotContain("portal-pass", noSecretText);
            module2.Import(new XiumiTransferRequest(withoutSecrets));
            raw2 = store2.Load()["xiumi"]!;
            Assert.Equal("xiumi-pass", Store.Decrypt(raw2["accounts"]![0]!["password"]!.GetValue<string>()));
            Assert.Equal("portal-pass", Store.Decrypt(raw2["portalAccounts"]![0]!["password"]!.GetValue<string>()));

            var bad = Path.Combine(dir, "bad.json");
            File.WriteAllText(bad, "{\"_kind\":\"other\"}");
            var invalid = Assert.Throws<RpcException>(() => module.PreviewImport(new XiumiTransferRequest(bad)));
            Assert.Contains("不是图文同步设置", invalid.Message);
            var missing = Assert.Throws<RpcException>(() => module.Import(new XiumiTransferRequest(Path.Combine(dir, "missing.json"))));
            Assert.Contains("找不到", missing.Message);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    // Local browser acceptance uses intercepted HTML only. Opt in on a machine with Edge/Chromium installed.
    [LocalBrowserFact]
    public async Task BrowserWorkflowFixture()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dx-xiumi-" + Guid.NewGuid().ToString("N"));
        var context = await Browser.LaunchPersistentAsync(dir, headless: true);
        try
        {
            await context.RouteAsync("**/*", route =>
            {
                var uri = new Uri(route.Request.Url);
                var html = uri.Host switch
                {
                    "xiumi.us" when uri.AbsolutePath == "/studio/v5" => EditorHtml,
                    "xiumi.us" => PapersHtml,
                    "i.vip.webportal.top" => "<iframe id='manageFramePage' src='https://demo.webportal.top/cn/manage_v2/newsManage.jsp?frame=true'></iframe>",
                    "demo.webportal.top" => NewsHtml,
                    "mp.weixin.qq.com" => "<h1>公众号后台模拟</h1>",
                    _ => "",
                };
                return route.FulfillAsync(new() { Status = 200, ContentType = "text/html; charset=utf-8", Body = html });
            });
            var workflow = new XiumiWorkflow();
            const string article = "https://xiumi.us/studio/v5#/paper/for/123";
            var request = new XiumiRequest("search", "活动", article, "目标公众号", "demo.webportal.top", "活动文章", "2026年活动", "待删除组件");
            async Task<XiumiResult> Run(string action) => await workflow.RunInContextAsync(context, request with { Action = action }, new Job("fixture", "xiumi-fixture"));
            Assert.Equal(article, Assert.Single((await Run("search")).Articles!).Url);
            Assert.Equal("活动文章", Assert.Single((await Run("search")).Articles!).Title);
            Assert.Contains("已打开", (await Run("openArticle")).Message);
            Assert.Contains("已定位", (await Run("locateBlock")).Message);
            Assert.Contains("已选中", (await Run("prepareSync")).Message);
            var editor = context.Pages.Single(p => p.Url == article);
            Assert.False(await editor.Locator("#other").IsCheckedAsync());
            Assert.True(await editor.Locator("#target").IsCheckedAsync());
            Assert.Contains("避免重复", (await Run("prepareSync")).Message);
            Assert.Contains("暂未检测", (await Run("verifySync")).Message);
            var wx = await context.NewPageAsync();
            await wx.GotoAsync("https://mp.weixin.qq.com/cgi-bin/appmsg?type=77&action=list_card");
            Assert.Contains("已检测到", (await Run("verifySync")).Message);
            Assert.Contains("已打开", (await Run("openNews")).Message);
            Assert.Contains("已选择分类", (await Run("prepareImport")).Message);
            var frame = context.Pages.Single(p => p.Url.Contains("manageFrameNewsManage")).Frames.Single(f => f.Url.Contains("newsManage.jsp"));
            Assert.True(await frame.Locator("#article").IsCheckedAsync());
            Assert.False(await frame.Locator("#similar").IsCheckedAsync());
            Assert.Equal("2026年活动", await frame.Locator("select").InputValueAsync());
            Assert.Contains("仍打开", (await Run("verifyImport")).Message);
            Assert.Contains("已导入并在网站列表找到", (await Run("confirmImport")).Message);
            Assert.Contains("请先准备", (await Run("confirmImport")).Message);
            Assert.Contains("已在当前网站文章列表找到", (await Run("verifyImport")).Message);
            Assert.Contains("已存在", (await Run("prepareImport")).Message);
            Assert.Contains("已点击分类", (await Run("prepareCategory")).Message);
            Assert.Equal("已选分类：2026年活动", await frame.Locator("#categoryResult").InnerTextAsync());
        }
        finally
        {
            await context.CloseAsync();
            Directory.Delete(dir, true);
        }
    }

    [LocalBrowserFact]
    public async Task BrowserPrepareSyncAutoOpensSelectedArticle()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dx-xiumi-auto-open-" + Guid.NewGuid().ToString("N"));
        var context = await Browser.LaunchPersistentAsync(dir, headless: true);
        try
        {
            await context.RouteAsync("**/*", route =>
            {
                var uri = new Uri(route.Request.Url);
                // 模拟真实站点进入图文后把 #/paper/for/<id> 重定向为 #/paper/for/<id>/cube/0。
                var html = uri.Host == "xiumi.us" && uri.AbsolutePath == "/studio/v5"
                    ? EditorHtml + "<script>if (location.hash.indexOf('/cube/') < 0) history.replaceState(null, '', location.pathname + location.hash + '/cube/0');</script>"
                    : uri.Host == "xiumi.us" ? PapersHtml : "";
                return route.FulfillAsync(new() { Status = 200, ContentType = "text/html; charset=utf-8", Body = html });
            });
            var workflow = new XiumiWorkflow();
            const string article = "https://xiumi.us/studio/v5#/paper/for/123";
            const string other = "https://xiumi.us/studio/v5#/paper/for/777";
            var request = new XiumiRequest("prepareSync", null, article, "目标公众号", null, null, null, null);
            var job = new Job("fixture", "xiumi-auto-open");
            // 未先点「打开选中图文」，直接准备同步时应自动进入该图文的编辑器。
            var prepared = await workflow.RunInContextAsync(context, request, job);
            Assert.Contains("已选中", prepared.Message);
            var editor = context.Pages.Single(p => p.Url.Contains("/123/cube/0", StringComparison.Ordinal));
            Assert.True(await editor.Locator("#target").IsCheckedAsync());
            Assert.False(await editor.Locator("#other").IsCheckedAsync());
            Assert.Contains("暂未检测", (await workflow.RunInContextAsync(context, request with { Action = "verifySync" }, job)).Message);

            var located = await workflow.RunInContextAsync(context, request with { Action = "locateBlock", Block = "待删除组件" }, job);
            Assert.Contains("已定位", located.Message);

            // 切换到另一篇选中文章时，应自动打开新文章的编辑器，而不是继续操作旧文章。
            var second = await workflow.RunInContextAsync(context, request with { ArticleUrl = other }, job);
            Assert.Contains("已选中", second.Message);
            Assert.Contains(context.Pages, p => p.Url.Contains("/777/cube/0", StringComparison.Ordinal));
        }
        finally
        {
            await context.CloseAsync();
            Directory.Delete(dir, true);
        }
    }

    [LocalBrowserFact]
    public async Task BrowserPrepareImportAutoEntersNewsFromDashboard()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dx-news-auto-" + Guid.NewGuid().ToString("N"));
        var context = await Browser.LaunchPersistentAsync(dir, headless: true);
        try
        {
            await context.RouteAsync("**/*", route =>
            {
                var uri = new Uri(route.Request.Url);
                if (uri.Host == "i.vip.webportal.top")
                {
                    if (uri.Query.Contains("manageFrameNewsManage", StringComparison.Ordinal) &&
                        !uri.Query.Contains("frommenu=1", StringComparison.Ordinal))
                        return route.FulfillAsync(new()
                        {
                            Status = 200, ContentType = "text/html; charset=utf-8",
                            Body = "<script>location.replace('https://i.vip.webportal.top/?siteId=0&_item=manageFrameZAllSiteStat&_lcid=2052');</script>",
                        });
                    if (uri.Query.Contains("manageFrameNewsManage", StringComparison.Ordinal))
                        return route.FulfillAsync(new()
                        {
                            Status = 200, ContentType = "text/html; charset=utf-8",
                            Body = "<iframe id='manageFramePage' src='https://demo.webportal.top/cn/manage_v2/newsManage.jsp?frame=true'></iframe>",
                        });
                    return route.FulfillAsync(new()
                    {
                        Status = 200, ContentType = "text/html; charset=utf-8",
                        Body = "<aside><a href='https://i.vip.webportal.top/?siteId=0&_item=manageFrameNewsManage&_lcid=2052&frommenu=1'><span>文章</span></a></aside>",
                    });
                }
                var html = uri.Host == "demo.webportal.top" ? NewsHtml : "";
                return route.FulfillAsync(new() { Status = 200, ContentType = "text/html; charset=utf-8", Body = html });
            });
            var workflow = new XiumiWorkflow();
            var request = new XiumiRequest("prepareImport", null, null, "目标公众号", null, "活动文章", "2026年活动", null);
            var job = new Job("fixture", "news-auto-dashboard");
            // 未先点「打开文章管理」，直接准备导入时应自动从概况页点左侧「文章」进入文章管理。
            var prepared = await workflow.RunInContextAsync(context, request, job);
            Assert.Contains("已选择分类", prepared.Message);
            var news = context.Pages.Single(p => p.Url.Contains("manageFrameNewsManage", StringComparison.Ordinal))
                .Frames.Single(f => f.Url.Contains("newsManage.jsp", StringComparison.Ordinal));
            Assert.True(await news.Locator("#article").IsCheckedAsync());
            Assert.Equal("2026年活动", await news.Locator("select").InputValueAsync());
        }
        finally
        {
            await context.CloseAsync();
            Directory.Delete(dir, true);
        }
    }

    [LocalBrowserFact]
    public async Task BrowserPrepareImportAcceptsAdmNewsFrameHost()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dx-news-adm-" + Guid.NewGuid().ToString("N"));
        var context = await Browser.LaunchPersistentAsync(dir, headless: true);
        try
        {
            await context.RouteAsync("**/*", route =>
            {
                var uri = new Uri(route.Request.Url);
                if (uri.Host == "i.vip.webportal.top")
                    return route.FulfillAsync(new()
                    {
                        Status = 200, ContentType = "text/html; charset=utf-8",
                        Body = "<script>location.replace('https://adm.webportal.top/index.jsp?url=https%3A%2F%2Fi.vip.webportal.top%2F%3FsiteId%3D0%26_item%3DmanageFrameNewsManage');</script>",
                    });
                if (uri.Host == "adm.webportal.top" && uri.AbsolutePath == "/index.jsp")
                    return route.FulfillAsync(new()
                    {
                        Status = 200, ContentType = "text/html; charset=utf-8",
                        Body = "<iframe id='manageFramePage' src='https://adm.webportal.top/cn/manage_v2/newsManage.jsp?frame=true'></iframe>",
                    });
                var html = uri.Host == "adm.webportal.top" ? NewsHtml
                    : uri.Host == "wd98smsc.webportal.top" ? "<div>企业网站</div>" : "";
                return route.FulfillAsync(new() { Status = 200, ContentType = "text/html; charset=utf-8", Body = html });
            });
            var workflow = new XiumiWorkflow();
            var request = new XiumiRequest("prepareImport", null, null, "目标公众号", "wd98smsc.webportal.top", "活动文章", "2026年活动", null);
            var job = new Job("fixture", "news-adm-host");
            var prepared = await workflow.RunInContextAsync(context, request, job);
            Assert.Contains("已选择分类", prepared.Message);
            var news = context.Pages.Single(p => p.Url.Contains("adm.webportal.top/index.jsp", StringComparison.Ordinal))
                .Frames.Single(f => f.Url.Contains("adm.webportal.top/cn/manage_v2/newsManage.jsp", StringComparison.Ordinal));
            Assert.True(await news.Locator("#article").IsCheckedAsync());
            Assert.Equal("2026年活动", await news.Locator("select").InputValueAsync());
        }
        finally
        {
            await context.CloseAsync();
            Directory.Delete(dir, true);
        }
    }

    private sealed class FixtureState
    {
        public bool XiumiLogged;
    }

    [LocalBrowserFact]
    public async Task BrowserAutoLoginReadsArticlesAndManagesWebsiteBackend()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "dx-xiumi-auto-" + Guid.NewGuid().ToString("N"));
        var oldData = Environment.GetEnvironmentVariable("DXB_DATA_DIR");
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", dataDir);
        var cfg = ConfigSchema.Defaults();
        cfg["xiumi"] = new JsonObject
        {
            ["portal"] = "demo.webportal.top",
            ["account"] = "目标公众号",
            ["category"] = "2026年活动",
            ["portalUsername"] = "portal-user",
            ["portalPassword"] = Store.Encrypt("portal-pass"),
            ["portalLang"] = "zh",
            ["headless"] = true,
            ["accounts"] = new JsonArray(
                new JsonObject { ["label"] = "秀米主号", ["username"] = "writer@example.com", ["enabled"] = true, ["password"] = Store.Encrypt("xiumi-pass") },
                new JsonObject { ["label"] = "错误账号", ["username"] = "wrong@example.com", ["enabled"] = true, ["password"] = Store.Encrypt("wrong-pass") }),
        };
        var workflow = new XiumiWorkflow(new MemoryConfig(cfg));
        IBrowserContext? xiumiContext = null;
        workflow.ConfigureContext = context =>
        {
            xiumiContext ??= context;
            var state = new FixtureState();
            return context.RouteAsync("**/*", route =>
            {
                var uri = new Uri(route.Request.Url);
                string html;
                if (uri.Host == "xiumi.us")
                {
                    if (uri.AbsolutePath == "/auth/success") { state.XiumiLogged = true; html = AuthSuccessHtml; }
                    else if (!state.XiumiLogged) html = XiumiLoginHtml;
                    else if (uri.AbsolutePath == "/studio/v5") html = EditorHtml;
                    else html = uri.AbsolutePath == "/papers-fixture" ? PapersHtml : HomeHtml;
                }
                else html = uri.Host switch
                {
                    "i.vip.webportal.top" => "<iframe id='manageFramePage' src='https://demo.webportal.top/cn/manage_v2/newsManage.jsp?frame=true'></iframe>",
                    "demo.webportal.top" when uri.AbsolutePath == "/portal.jsp" => PortalLoginHtml,
                    "demo.webportal.top" => NewsHtml,
                    "mp.weixin.qq.com" => "<h1>公众号后台模拟</h1>",
                    _ => "",
                };
                return route.FulfillAsync(new() { Status = 200, ContentType = "text/html; charset=utf-8", Body = html });
            });
        };
        var job = new Job("fixture", "xiumi-auto-fixture");
        const string article = "https://xiumi.us/studio/v5#/paper/for/123";
        try
        {
            var search = new XiumiRequest("search", "活动", null, null, null, null, null, null, "writer@example.com");
            var found = await workflow.RunAsync(search, job);
            Assert.Contains("已自动登录秀米账号", found.Message);
            Assert.Equal(article, Assert.Single(found.Articles!).Url);
            Assert.Equal("活动文章", Assert.Single(found.Articles!).Title);
            // 自动登录后必须进入文章列表，而不是停在首页或 /auth/success（直接访问 #/studio/papers）。
            Assert.Contains(xiumiContext!.Pages, p => p.Url.Contains("#/studio/papers", StringComparison.Ordinal));
            Assert.Single(Directory.GetDirectories(Path.Combine(dataDir, "profiles"), "xiumi-*"));

            // 已登录态停留在首页（页面可能不显示可见的“退出登录”）时，再次读取也必须直达文章列表并读到图文。
            var homePage = xiumiContext.Pages.First(p => p.Url.Contains("xiumi.us", StringComparison.Ordinal));
            await homePage.GotoAsync("https://xiumi.us/");
            await homePage.ReloadAsync();
            var resumed = await workflow.RunAsync(search, job);
            Assert.Equal(article, Assert.Single(resumed.Articles!).Url);
            Assert.Contains("读取到", resumed.Message);

            var wrong = await workflow.RunAsync(search with { LoginAccount = "wrong@example.com" }, job);
            Assert.Contains("秀米登录失败", wrong.Message);
            Assert.DoesNotContain("wrong-pass", wrong.Message);
            Assert.Equal(2, Directory.GetDirectories(Path.Combine(dataDir, "profiles"), "xiumi-*").Length);

            var portal = new XiumiRequest("openNews", null, null, "目标公众号", "demo.webportal.top", "活动文章", "2026年活动", null);
            var opened = await workflow.RunAsync(portal, job);
            Assert.Contains("已自动登录网站后台账号", opened.Message);
            Assert.Contains("已打开文章管理", opened.Message);
            Assert.Single(Directory.GetDirectories(Path.Combine(dataDir, "profiles"), "webportal-*"));
            Assert.Contains("已选择分类", (await workflow.RunAsync(portal with { Action = "prepareImport" }, job)).Message);
            Assert.Contains("已导入并在网站列表找到", (await workflow.RunAsync(portal with { Action = "confirmImport" }, job)).Message);
            Assert.Contains("已点击分类", (await workflow.RunAsync(portal with { Action = "prepareCategory" }, job)).Message);
            Assert.Contains("已关闭秀米浏览器", (await workflow.RunAsync(new XiumiRequest("close", null, null, null, null, null, null, null), job)).Message);
            Assert.Contains("已关闭网站后台浏览器", (await workflow.RunAsync(new XiumiRequest("closePortal", null, null, null, null, null, null, null), job)).Message);
        }
        finally
        {
            workflow.Shutdown();
            Environment.SetEnvironmentVariable("DXB_DATA_DIR", oldData);
            await Task.Delay(500);
            for (var i = 0; i < 8; i++)
            {
                try { if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true); break; }
                catch (IOException) { await Task.Delay(300); }
                catch (UnauthorizedAccessException) { await Task.Delay(300); }
            }
        }
    }

    [LocalBrowserFact]
    public async Task BrowserPortalAccountsUseIndependentProfilesLanguageAndCategory()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "dx-portal-accounts-" + Guid.NewGuid().ToString("N"));
        var oldData = Environment.GetEnvironmentVariable("DXB_DATA_DIR");
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", dataDir);
        var cfg = ConfigSchema.Defaults();
        cfg["xiumi"] = new JsonObject
        {
            ["headless"] = true,
            ["accounts"] = new JsonArray(),
            ["portalAccounts"] = new JsonArray(
                new JsonObject
                {
                    ["label"] = "中文站", ["portal"] = "demo.webportal.top", ["username"] = "portal-zh",
                    ["password"] = Store.Encrypt("zh-pass"), ["enabled"] = true, ["lang"] = "zh",
                    ["account"] = "目标公众号", ["category"] = "2026年活动",
                },
                new JsonObject
                {
                    ["label"] = "英文站", ["portal"] = "en.webportal.top", ["username"] = "portal-en",
                    ["password"] = Store.Encrypt("en-pass"), ["enabled"] = true, ["lang"] = "en",
                    ["account"] = "英文公众号", ["category"] = "Eventin 2026",
                },
                new JsonObject
                {
                    ["label"] = "停用站", ["portal"] = "off.webportal.top", ["username"] = "off-user",
                    ["password"] = Store.Encrypt("off-pass"), ["enabled"] = false, ["lang"] = "zh",
                    ["account"] = "备用公众号", ["category"] = "",
                }),
        };
        var workflow = new XiumiWorkflow(new MemoryConfig(cfg));
        var contexts = new List<IBrowserContext>();
        workflow.ConfigureContext = context =>
        {
            lock (contexts) contexts.Add(context);
            var portalHost = "demo.webportal.top";
            return context.RouteAsync("**/*", route =>
            {
                var uri = new Uri(route.Request.Url);
                string html;
                if (uri.Host == "i.vip.webportal.top")
                    html = $"<iframe id='manageFramePage' src='https://{portalHost}/manage_v2/newsManage.jsp?frame=true'></iframe>";
                else if (uri.Host == "demo.webportal.top" && uri.AbsolutePath == "/portal.jsp")
                {
                    portalHost = "demo.webportal.top";
                    html = PortalLoginHtml.Replace("portal-user", "portal-zh").Replace("portal-pass", "zh-pass");
                }
                else if (uri.Host == "en.webportal.top" && uri.AbsolutePath == "/portal.jsp")
                {
                    portalHost = "en.webportal.top";
                    html = PortalLoginHtml.Replace("portal-user", "portal-en").Replace("portal-pass", "en-pass");
                }
                else if (uri.Host == "demo.webportal.top")
                {
                    portalHost = "demo.webportal.top";
                    html = NewsHtml;
                }
                else if (uri.Host == "en.webportal.top")
                {
                    portalHost = "en.webportal.top";
                    html = NewsHtml.Replace("目标公众号", "英文公众号").Replace("2026年活动", "Eventin 2026");
                }
                else html = "";
                return route.FulfillAsync(new() { Status = 200, ContentType = "text/html; charset=utf-8", Body = html });
            });
        };
        var job = new Job("fixture", "portal-accounts-fixture");
        try
        {
            var zh = new XiumiRequest("openNews", null, null, null, "demo.webportal.top", "活动文章", null, null, null, "portal-zh");
            var openedZh = await workflow.RunAsync(zh, job);
            Assert.Contains("已自动登录网站后台账号「portal-zh」", openedZh.Message);
            Assert.Contains("已打开文章管理", openedZh.Message);
            Assert.Single(Directory.GetDirectories(Path.Combine(dataDir, "profiles"), "webportal-*"));
            Assert.Contains("已选择分类「2026年活动」",
                (await workflow.RunAsync(zh with { Action = "prepareImport" }, job)).Message);

            var en = new XiumiRequest("openNews", null, null, null, "en.webportal.top", "活动文章", null, null, null, "portal-en");
            var openedEn = await workflow.RunAsync(en, job);
            Assert.Contains("已自动登录网站后台账号「portal-en」", openedEn.Message);
            Assert.Equal(2, Directory.GetDirectories(Path.Combine(dataDir, "profiles"), "webportal-*").Length);

            // 切到英文账号再切回中文账号，旧导入准备态必须已清空，需要重新打开文章管理。
            Assert.Contains("请先准备当前文章导入", (await workflow.RunAsync(zh with { Action = "confirmImport" }, job)).Message);
            Assert.Contains("已打开文章管理", (await workflow.RunAsync(zh, job)).Message);
            Assert.Contains("已选择分类「2026年活动」", (await workflow.RunAsync(zh with { Action = "prepareImport" }, job)).Message);
            Assert.Contains("已导入并在网站列表找到", (await workflow.RunAsync(zh with { Action = "confirmImport" }, job)).Message);
            Assert.Contains("已点击分类「2026年活动」", (await workflow.RunAsync(zh with { Action = "prepareCategory" }, job)).Message);

            Assert.Contains("已自动登录网站后台账号「portal-en」", (await workflow.RunAsync(en, job)).Message);
            Assert.Contains("已选择分类「Eventin 2026」", (await workflow.RunAsync(en with { Action = "prepareImport" }, job)).Message);
            Assert.Contains("已导入并在网站列表找到", (await workflow.RunAsync(en with { Action = "confirmImport" }, job)).Message);
            Assert.Contains("已点击分类「Eventin 2026」", (await workflow.RunAsync(en with { Action = "prepareCategory" }, job)).Message);
            IBrowserContext? enContext;
            lock (contexts) enContext = contexts.LastOrDefault();
            Assert.NotNull(enContext);
            var enFrame = enContext!.Pages.SelectMany(p => p.Frames).Single(f => f.Url.Contains("en.webportal.top/manage_v2/newsManage.jsp"));
            Assert.Equal("已选分类：Eventin 2026", await enFrame.Locator("#categoryResult").InnerTextAsync());

            var disabled = new XiumiRequest("openNews", null, null, null, "off.webportal.top", "活动文章", null, null, null, "off-user");
            var off = await workflow.RunAsync(disabled, job);
            Assert.Contains("已停用", off.Message);
            Assert.DoesNotContain("off-pass", off.Message);
        }
        finally
        {
            workflow.Shutdown();
            Environment.SetEnvironmentVariable("DXB_DATA_DIR", oldData);
            await Task.Delay(500);
            for (var i = 0; i < 8; i++)
            {
                try { if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true); break; }
                catch (IOException) { await Task.Delay(300); }
                catch (UnauthorizedAccessException) { await Task.Delay(300); }
            }
        }
    }

    [LocalBrowserFact]
    public async Task BrowserPortalWithoutSavedPasswordDoesNotOpenLoginPage()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "dx-portal-nopass-" + Guid.NewGuid().ToString("N"));
        var oldData = Environment.GetEnvironmentVariable("DXB_DATA_DIR");
        Environment.SetEnvironmentVariable("DXB_DATA_DIR", dataDir);
        var cfg = ConfigSchema.Defaults();
        cfg["xiumi"] = new JsonObject
        {
            ["headless"] = true,
            ["accounts"] = new JsonArray(),
            ["portalAccounts"] = new JsonArray(
                new JsonObject
                {
                    ["label"] = "集团账号", ["portal"] = "https://demo.webportal.top/portal.jsp", ["username"] = "ustfg",
                    ["password"] = "", ["enabled"] = true, ["lang"] = "zh",
                    ["account"] = "大星网络", ["category"] = "2026年活动",
                }),
        };
        var workflow = new XiumiWorkflow(new MemoryConfig(cfg));
        var portalRequests = 0;
        workflow.ConfigureContext = context => context.RouteAsync("**/*", route =>
        {
            if (new Uri(route.Request.Url).Host.EndsWith("webportal.top", StringComparison.OrdinalIgnoreCase)) portalRequests++;
            return route.FulfillAsync(new() { Status = 200, ContentType = "text/html; charset=utf-8", Body = PortalLoginHtml });
        });
        var job = new Job("fixture", "portal-nopass-fixture");
        try
        {
            var request = new XiumiRequest("loginPortal", null, null, null, "https://demo.webportal.top/portal.jsp", "活动文章", null, null, null, "ustfg");
            var result = await workflow.RunAsync(request, job);
            Assert.Contains("未保存登录密码", result.Message);
            Assert.Contains("编辑后台账号", result.Message);
            Assert.Equal(0, portalRequests);

            // 编辑补填密码保存后，同一账号会记录 PasswordSet，供下一次点击自动登录。
            var store = new MemoryConfig(ConfigSchema.Defaults());
            var module = new XiumiModule(store, null!, null!);
            var saved = module.Save(new XiumiSaveRequest(null, null, null,
                Headless: true,
                Accounts: Array.Empty<XiumiAccountInput>(),
                PortalAccounts: [new PortalAccountInput("集团账号", "https://demo.webportal.top/portal.jsp", "ustfg", true, "portal-pass", "zh", "大星网络", "2026年活动")]));
            Assert.True(saved.PortalAccounts![0].PasswordSet);
            Assert.Equal("portal-pass", Store.Decrypt(store.Load()["xiumi"]!["portalAccounts"]![0]!["password"]!.GetValue<string>()));
        }
        finally
        {
            workflow.Shutdown();
            Environment.SetEnvironmentVariable("DXB_DATA_DIR", oldData);
            await Task.Delay(500);
            for (var i = 0; i < 8; i++)
            {
                try { if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true); break; }
                catch (IOException) { await Task.Delay(300); }
                catch (UnauthorizedAccessException) { await Task.Delay(300); }
            }
        }
    }

    private const string XiumiLoginHtml = """
        <form name="phoneForm">
        <input name="email" oninput="schedule()"><input name="password" type="password" oninput="schedule()">
        <label><input type="checkbox" onchange="schedule()"></label>
        <button id="go" type="submit" disabled onclick="login(); return false;">登录</button>
        </form>
        <script>
        var timer;
        function schedule() {
          clearTimeout(timer);
          timer = setTimeout(function() {
            var e = document.querySelector('[name=email]').value;
            var p = document.querySelector('[name=password]').value;
            var c = document.querySelector('input[type=checkbox]').checked;
            document.getElementById('go').disabled = !(e && p && c);
          }, 180);
        }
        function login() {
          var e = document.querySelector('[name=email]').value;
          var p = document.querySelector('[name=password]').value;
          if (e === 'writer@example.com' && p === 'xiumi-pass') { location.href = 'https://xiumi.us/auth/success'; }
          else { var d = document.createElement('div'); d.className = 'alert-danger'; d.textContent = '账号或密码错误'; document.body.appendChild(d); }
        }
        </script>
        """;

    private const string PortalLoginHtml = """
        <input id="regForm_cacct"><input id="regForm_pwd" type="password">
        <button type="button" onclick="portalLogin()">登 录</button>
        <script>
        function portalLogin() {
          var u = document.getElementById('regForm_cacct').value;
          var p = document.getElementById('regForm_pwd').value;
          if (u === 'portal-user' && p === 'portal-pass') { document.body.innerHTML = '<div>企业网站</div>'; }
          else { var d = document.createElement('div'); d.className = 'alert-danger'; d.textContent = '账号或密码错误'; document.body.appendChild(d); }
        }
        </script>
        """;

    private const string AuthSuccessHtml = """
        <div>退出登录</div>
        <script>setTimeout(function(){ location.href = 'https://xiumi.us/#/'; }, 150);</script>
        """;

    private const string HomeHtml = """
        <a href="#/studio/papers">我的秀米</a>
        <div id="app">首页</div>
        <script>
        window.addEventListener('hashchange', function() {
          if (location.hash.indexOf('/studio/papers') >= 0) {
            fetch('/papers-fixture').then(function(r) { return r.text(); }).then(function(h) { document.body.innerHTML = h; });
          }
        });
        </script>
        """;

    private const string PapersHtml = """
        <input placeholder="输入标题或描述">
        <div class="my-show-mask show-preview paper">
          <div class="spotlight-actions text-center">
            <div class="show-action"><span>预览</span></div>
            <a href="/studio/v5#/paper/for/123"><span>编辑</span></a>
            <a href="#/shows/123"><span>状态</span></a>
          </div>
          <div class="show-action-mid-bar show-desc">
            <div class="textarea-preview title ng-binding" ng-bind="sh.title">活动文章</div>
          </div>
        </div>
        <div class="my-show-mask show-preview paper">
          <div class="spotlight-actions text-center">
            <div class="show-action"><span>预览</span></div>
            <a href="/studio/v5#/paper/for/777"><span>编辑</span></a>
            <a href="#/shows/777"><span>状态</span></a>
          </div>
          <div class="show-action-mid-bar show-desc">
            <div class="textarea-preview title ng-binding" ng-bind="sh.title">另一篇</div>
          </div>
        </div>
        """;
    private const string EditorHtml = """
        <header><nav><button class="op-btn"><span class="op-btn-inset-desc">保存</span></button>
        <div class="btn-dropdown op-more btn-group">
        <button class="btn-img op-btn done" onclick="document.querySelector('.dropdown-menu').hidden=false"><span class="op-btn-inset-desc">导出</span></button>
        <ul class="dropdown-menu" hidden><li><a onclick="document.querySelector('.wx-user-panel').hidden=false">同步到公众号</a></li></ul>
        </div></nav></header>
        <div class="tn-editing-block" onclick="document.querySelector('.op-cp-delete').hidden=false">待删除组件</div>
        <div class="op-cp-delete" hidden><button>删除</button></div>
        <div class="wx-user-panel wx-pack-panel" hidden>
        <div><span class="wx-username">其他公众号</span><input class="wx-user-check" type="checkbox" id="other" checked></div>
        <div><span class="wx-username">目标公众号</span><input class="wx-user-check" type="checkbox" id="target"></div>
        </div>
        """;
    private const string NewsHtml = """
        <button onclick="document.getElementById('menu').hidden=false">批量添加</button>
        <div id="menu" hidden><button onclick="document.getElementById('newsWechatOfficialAccounts_container').hidden=false;this.parentElement.hidden=true">公众号导入</button></div>
        <div id="newsWechatOfficialAccounts_container" hidden>
        <div><span class="oa_name">其他公众号</span><button class="import_btn">导入文章</button></div>
        <div><span class="oa_name">目标公众号</span><button class="import_btn" onclick="document.getElementById('newsImportFromWechatOfficialAccount_container').hidden=false;document.getElementById('newsWechatOfficialAccounts_container').hidden=true">导入文章</button></div>
        </div>
        <div id="newsImportFromWechatOfficialAccount_container" hidden>
        <select class="target_group_select"><option>请选择分类</option><option>2026年活动</option></select>
        <ul><li class="jz-table-dd-item jz-table-row" data-id="1"><span class="table_tl">活动文章</span><label class="jz-checkbox-wrapper"><input class="jz-checkbox-input" type="checkbox" id="article"></label></li>
        <li class="jz-table-dd-item jz-table-row" data-id="2"><span class="table_tl">活动文章扩展</span><label class="jz-checkbox-wrapper"><input class="jz-checkbox-input" type="checkbox" id="similar"></label></li></ul>
        <button onclick="this.parentElement.hidden=true;document.getElementById('imported').hidden=false">导 入</button></div>
        <ol><li id="imported" class="jz-table-dd-item" data-id="3" hidden><span class="table_tl">活动文章</span><label class="jz-checkbox-wrapper"><input class="jz-checkbox-input" type="checkbox"></label></li></ol>
        <button onclick="document.getElementById('batch').hidden=false">批量操作</button><div id="batch" hidden><span>修改</span><span onclick="document.getElementById('categoryResult').textContent='已选分类：2026年活动'">2026年活动</span></div>
        <div id="categoryResult"></div>
        """;
}
