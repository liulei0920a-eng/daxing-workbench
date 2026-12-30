using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Playwright;

namespace DxCore.Checkin;

/// <summary>
/// 打卡编排：单账号跑一遍、全量顺序跑、命令行入口、诊断探测。
/// 页面级动作全在 <see cref="LoginFlow"/> 与 <see cref="SigninFlow"/>，这里只负责
/// 「开浏览器 → 复用登录态或登录 → 签到 → 关浏览器 → 记状态」这条主线。
/// </summary>
internal static class CheckinRunner
{
    public const string Url = "https://best.lk888.ai/home";

    /// <summary>
    /// 跑一个账号，返回 {label, username, status, detail, seconds}。
    /// status：clicked / already / failed。异常一律折成 detail，不往外抛，
    /// 否则一个账号崩掉会让整批停下。
    /// </summary>
    public static async Task<JsonObject> CheckinOneAsync(JsonObject account, JsonObject cfg, Job? job = null)
    {
        var label = JsonHelp.Str(account, "label");
        var username = JsonHelp.Str(account, "username");
        if (label.Length == 0) label = username.Length > 0 ? username : "(未命名)";
        var sw = Stopwatch.StartNew();
        var result = new JsonObject
        {
            ["label"] = label,
            ["username"] = username,
            ["status"] = "failed",
            ["detail"] = "",
        };
        var profile = Path.Combine(Store.AppDir(), "profiles", Store.AccountSlug(username));
        Directory.CreateDirectory(profile);

        IBrowserContext? ctx = null;
        try
        {
            ctx = await Browser.LaunchPersistentAsync(profile,
                headless: JsonHelp.Flag(cfg, "headless", true), viewportWidth: 1440, viewportHeight: 900)
                .ConfigureAwait(false);
            var page = ctx.Pages.Count > 0 ? ctx.Pages[0] : await ctx.NewPageAsync().ConfigureAwait(false);
            page.SetDefaultTimeout(12000);

            Store.Log($"[{label}] 打开 {Url}");
            await page.GotoAsync(Url, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.DOMContentLoaded,
                Timeout = 40000,
            }).ConfigureAwait(false);
            await page.WaitForTimeoutAsync(3000).ConfigureAwait(false);

            if (await LoginFlow.IsLoggedInAsync(page).ConfigureAwait(false))
            {
                Store.Log($"[{label}] 复用已保存的登录态");
            }
            else
            {
                Store.Log($"[{label}] 未登录，开始自动登录（密码登录 + OCR 验证码）");
                var pwRaw = JsonHelp.Str(account, "password");
                if (pwRaw.Length == 0)
                {
                    result["detail"] = "登录态已过期且未保存密码，请在设置里编辑该账号补填密码";
                    Store.Log($"[{label}] {result["detail"]}");
                    return Finish(result, sw);
                }
                string password;
                try { password = Store.Decrypt(pwRaw); }
                catch (Exception e)
                {
                    result["detail"] = $"密码解密失败：{e.Message}（请重新在设置里填写密码）";
                    return Finish(result, sw);
                }

                var maxRetry = JsonHelp.Clamp(JsonHelp.Int(cfg["max_captcha_retry"], 8), 1, 30);
                try
                {
                    if (!await LoginFlow.DoLoginAsync(page, username, password, maxRetry).ConfigureAwait(false))
                    {
                        result["detail"] = $"登录失败（已重试 {maxRetry} 次）";
                        await TryScreenshotAsync(page, "fail_login_" + Store.AccountSlug(username))
                            .ConfigureAwait(false);
                        return Finish(result, sw);
                    }
                }
                catch (OcrUnavailable e)
                {
                    result["detail"] = e.Message;
                    Store.Log($"[{label}] {e.Message}");
                    return Finish(result, sw);
                }
                await page.WaitForTimeoutAsync(1500).ConfigureAwait(false);
            }

            // 公告弹窗可能登录成功后才出现
            await page.WaitForTimeoutAsync(900).ConfigureAwait(false);
            await LoginFlow.DismissOverlaysAsync(page).ConfigureAwait(false);
            Store.Log($"[{label}] 开始签到");
            var r = await SigninFlow.DoCheckinAsync(page).ConfigureAwait(false);
            result["status"] = JsonHelp.Str(r, "status", "failed");
            result["detail"] = JsonHelp.Str(r, "detail");
            await TryScreenshotAsync(page, "checkin_" + Store.AccountSlug(username)).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            var raw = $"{e.GetType().Name}: {e.Message}";
            var shortText = raw.Split("Call log:")[0].Trim();
            if (raw.Contains("intercepts pointer events"))
                shortText += "（页面弹窗遮住了点击目标，已尝试自动关闭）";
            result["detail"] = JsonHelp.Truncate(shortText, 300);
            Store.Log($"[{label}] 异常：{JsonHelp.Truncate(raw, 800)}");
        }
        finally
        {
            if (ctx is not null)
            {
                try { await ctx.CloseAsync().ConfigureAwait(false); } catch { /* 已关 */ }
            }
        }
        return Finish(result, sw);
    }

    private static JsonObject Finish(JsonObject result, Stopwatch sw)
    {
        result["seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 1);
        return result;
    }

    private static async Task TryScreenshotAsync(IPage page, string name)
    {
        try
        {
            await page.ScreenshotAsync(new PageScreenshotOptions
            {
                Path = Path.Combine(Store.AppDir(), name + ".png"),
            }).ConfigureAwait(false);
        }
        catch { /* 截图失败不影响打卡 */ }
    }

    /// <summary>命令行入口（计划任务与开机自检走这里）。返回进程退出码。</summary>
    public static int RunCli(bool force = false)
    {
        try
        {
            var cfg = Store.LoadConfig();
            Store.Log("=== 每日打卡任务启动（.NET）===");
            if (!JsonHelp.Flag(cfg, "enabled", true))
            {
                Store.Log("任务已在配置中禁用，跳过");
                return 0;
            }
            if (!force && ShouldSkipToday(Store.LoadState(), DateTime.Now))
            {
                Store.Log("今天已成功打卡，跳过本次触发（开机/定时重复）");
                return 0;
            }
            var result = RunAll(cfg);
            var total = result["total"]?.GetValue<int>() ?? 0;
            return total == 0 || result["ok"]?.GetValue<int>() == total ? 0 : 1;
        }
        catch (Exception e)
        {
            Store.Log($"打卡任务失败：{e.GetType().Name}: {e.Message}");
            return 1;
        }
    }

    internal static bool ShouldSkipToday(JsonObject state, DateTime now)
        => JsonHelp.Str(state, "last_success_date") == now.ToString("yyyy-MM-dd");

    /// <summary>只在全部启用账号成功时更新状态，部分失败留给下次补打。</summary>
    internal static JsonObject? SuccessState(JsonObject result, JsonObject previous, DateTime now)
    {
        var total = result["total"]?.GetValue<int>() ?? 0;
        var ok = result["ok"]?.GetValue<int>() ?? 0;
        if (total <= 0 || ok != total) return null;
        var state = previous.DeepClone().AsObject();
        state["last_success_date"] = now.ToString("yyyy-MM-dd");
        state["last_success_time"] = now.ToString("HH:mm:ss");
        state["last_success_count"] = ok;
        return state;
    }

    public static JsonObject RunAll(JsonObject cfg, Job? job = null)
    {
        job?.Check();
        // 计划任务与手动测试可能同时触发，不能共用同一浏览器 profile。
        var suffix = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Store.AppDir())))[..24];
        using var mutex = new Mutex(false, @"Local\DailyCheckinCheckin-" + suffix);
        bool acquired;
        try { acquired = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new InvalidOperationException("已有打卡任务正在运行，请等待完成");
        try
        {
            var result = RunAccounts(cfg, job);
            var state = SuccessState(result, Store.LoadState(), DateTime.Now);
            if (state is not null)
            {
                Store.SaveState(state);
                Store.Log($"已记录今日成功状态：{state["last_success_date"]}（{state["last_success_count"]} 个账号）");
            }
            return result;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static JsonObject RunAccounts(JsonObject cfg, Job? job = null)
    {
        var accounts = new List<JsonObject>();
        if (cfg["accounts"] is JsonArray arr)
        {
            foreach (var a in arr)
            {
                if (a is JsonObject ao && JsonHelp.Flag(ao, "enabled", true)) accounts.Add(ao);
            }
        }
        if (accounts.Count == 0)
        {
            Store.Log("没有启用的账号，跳过");
            return new JsonObject
            {
                ["results"] = new JsonArray(),
                ["ok"] = 0,
                ["total"] = 0,
                ["summary"] = "没有执行任何账号",
            };
        }

        var results = new JsonArray();
        var ok = 0;
        for (var i = 0; i < accounts.Count; i++)
        {
            job?.Check();
            job?.Progress("正在打卡", i, accounts.Count, $"第 {i + 1}/{accounts.Count} 个账号");
            var r = CheckinOneAsync(accounts[i], cfg, job).GetAwaiter().GetResult();
            var status = JsonHelp.Str(r, "status");
            if (status is "clicked" or "already") ok++;
            Store.Log($"[{JsonHelp.Str(r, "label")}] 结果：{status} | {JsonHelp.Str(r, "detail")} | 耗时 {r["seconds"]}s");
            results.Add(r);
        }
        Store.Log($"=== 本次完成：{ok}/{accounts.Count} 个账号成功 ===");
        var lines = results.Select(r =>
            $"{JsonHelp.Str(r as JsonObject, "label")}：{JsonHelp.Str(r as JsonObject, "status")} — {JsonHelp.Str(r as JsonObject, "detail")}");
        return new JsonObject
        {
            ["results"] = results,
            ["ok"] = ok,
            ["total"] = accounts.Count,
            ["summary"] = string.Join("\n", lines),
        };
    }

    /// <summary>诊断：验证浏览器 + 登录弹窗 + 验证码 OCR，不提交登录。</summary>
    public static async Task<JsonObject> ProbeLoginPageAsync()
    {
        var outObj = new JsonObject
        {
            ["browser"] = false, ["home"] = false, ["dialog"] = false,
            ["tab"] = false, ["agreement"] = false, ["captcha"] = false,
            ["ocr"] = (string?)null, ["error"] = "",
        };
        var profile = Path.Combine(Store.AppDir(), "profiles", "__probe__");
        Directory.CreateDirectory(profile);
        IBrowserContext? ctx = null;
        try
        {
            ctx = await Browser.LaunchPersistentAsync(profile, headless: true,
                viewportWidth: 1440, viewportHeight: 900).ConfigureAwait(false);
            outObj["browser"] = true;
            var page = ctx.Pages.Count > 0 ? ctx.Pages[0] : await ctx.NewPageAsync().ConfigureAwait(false);
            page.SetDefaultTimeout(12000);
            await page.GotoAsync(Url, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.DOMContentLoaded,
                Timeout = 40000,
            }).ConfigureAwait(false);
            await page.WaitForTimeoutAsync(3000).ConfigureAwait(false);
            outObj["home"] = true;

            if (!await LoginFlow.IsLoggedInAsync(page).ConfigureAwait(false))
            {
                await page.Locator("button.denglu-trigger")
                    .ClickAsync(new LocatorClickOptions { Timeout = 10000 }).ConfigureAwait(false);
                await page.WaitForTimeoutAsync(900).ConfigureAwait(false);
                outObj["dialog"] = await page.Locator(".login-overlay").CountAsync().ConfigureAwait(false) > 0;
                await page.GetByText("密码登录", new PageGetByTextOptions { Exact = true }).First
                    .ClickAsync(new LocatorClickOptions { Timeout = 8000 }).ConfigureAwait(false);
                await page.WaitForTimeoutAsync(700).ConfigureAwait(false);
                outObj["tab"] = await page.Locator("input[name=\"username\"]").CountAsync().ConfigureAwait(false) > 0;
                outObj["agreement"] = await LoginFlow.EnsureAgreementAsync(page).ConfigureAwait(false);
                var src = await page.Locator(".tuxing-yzm-img img").GetAttributeAsync("src",
                    new LocatorGetAttributeOptions { Timeout = 6000 }).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(src) && src.StartsWith("data:image"))
                {
                    outObj["captcha"] = true;
                    outObj["ocr"] = Captcha.Solve(Convert.FromBase64String(src.Split(',', 2)[1]));
                }
            }
            else
            {
                outObj["dialog"] = outObj["tab"] = outObj["captcha"] = outObj["agreement"] = true;
                outObj["ocr"] = "(already logged in, captcha skipped)";
            }
        }
        catch (Exception e)
        {
            outObj["error"] = $"{e.GetType().Name}: {e.Message}";
            Store.Log($"[probe] {outObj["error"]}");
        }
        finally
        {
            if (ctx is not null)
            {
                try { await ctx.CloseAsync().ConfigureAwait(false); } catch { /* 已关 */ }
            }
        }
        return outObj;
    }
}
