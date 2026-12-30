using System.Text.Json.Nodes;
using Microsoft.Playwright;

namespace DxCore.Checkin;

/// <summary>
/// 签到流程：打开签到面板、读按钮状态、点签到、判定结果。
///
/// 判定要点（踩过坑）：点下去的瞬间按钮会进入 is-loading（disabled=true 但并没有签成功），
/// 所以「已签到」只看 is-signed 类名或文案，不能看 disabled。
/// </summary>
internal static class SigninFlow
{
    private const string SigninMenu = "button.menu-action-item-signin";
    private const string SigninPanel = "div.qiandao-panel";
    private const string SigninButton = "button.signin-btn";

    /// <summary>读签到按钮状态：找到没有、什么文案、是否禁用/加载中/已签。</summary>
    public static async Task<JsonObject> SigninStateAsync(IPage page)
    {
        try
        {
            var json = await page.EvaluateAsync<string>("""
                () => {
                    const panel = document.querySelector('div.qiandao-panel');
                    const root = panel || document;
                    let btn = root.querySelector('button.signin-btn');
                    if (!btn && panel) {
                        btn = [...panel.querySelectorAll('button')].find(b => {
                            const t = (b.innerText || '').trim();
                            return /签到|领取/.test(t) && !/关闭/.test(t);
                        });
                    }
                    if (!btn) return JSON.stringify({found: false});
                    const text = (btn.innerText || '').trim().replace(/\s+/g, ' ').slice(0, 80);
                    return JSON.stringify({
                        found: true,
                        text: text,
                        disabled: !!btn.disabled,
                        loading: btn.classList.contains('is-loading'),
                        signed: btn.classList.contains('is-signed') || /已签|明日再来/.test(text)
                    });
                }
                """).ConfigureAwait(false);
            return JsonNode.Parse(json ?? "{}") as JsonObject ?? new JsonObject();
        }
        catch (Exception e)
        {
            Store.Log($"  读取签到按钮状态失败：{e.GetType().Name}: {e.Message}");
            return new JsonObject();
        }
    }

    /// <summary>菜单项文案带「今日已签 / 明日再来」时，说明今天确实签过了。</summary>
    private static async Task<bool> MenuSaysSignedAsync(IPage page)
    {
        try
        {
            var t = await page.EvaluateAsync<string>("""
                () => {
                    const m = document.querySelector('button.menu-action-item-signin');
                    return m ? (m.innerText || '') : '';
                }
                """).ConfigureAwait(false) ?? "";
            return t.Contains("今日已签") || t.Contains("明日再来");
        }
        catch { return false; }
    }

    private static async Task CloseSigninPanelAsync(IPage page)
    {
        try
        {
            var b = page.Locator($"{SigninPanel} button.close-btn");
            if (await b.CountAsync().ConfigureAwait(false) > 0 &&
                await b.First.IsVisibleAsync().ConfigureAwait(false))
            {
                await b.First.ClickAsync(new LocatorClickOptions { Timeout = 3000 }).ConfigureAwait(false);
                await page.WaitForTimeoutAsync(300).ConfigureAwait(false);
            }
        }
        catch { /* 忽略 */ }
    }

    /// <summary>
    /// 打开签到面板：清弹窗 → 点右上角菜单 → 点签到项。
    /// 菜单项找不到时按文案兜底（站点改版时类名会变，文案相对稳定）。
    /// </summary>
    private static async Task<bool> OpenSigninPanelAsync(IPage page)
    {
        await LoginFlow.DismissOverlaysAsync(page).ConfigureAwait(false);
        var trig = page.Locator("button.action-menu-trigger");
        try
        {
            await trig.ClickAsync(new LocatorClickOptions { Timeout = 8000 }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Store.Log($"  右上角按钮点击受阻（{e.GetType().Name}），关闭弹窗后重试");
            await LoginFlow.DismissOverlaysAsync(page).ConfigureAwait(false);
            await trig.ClickAsync(new LocatorClickOptions { Timeout = 8000 }).ConfigureAwait(false);
        }
        await page.WaitForTimeoutAsync(800).ConfigureAwait(false);

        var item = page.Locator(SigninMenu);
        if (await item.CountAsync().ConfigureAwait(false) > 0 &&
            await item.First.IsVisibleAsync().ConfigureAwait(false))
        {
            try
            {
                await item.First.ClickAsync(new LocatorClickOptions { Timeout = 8000 })
                    .ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Store.Log($"  菜单签到项点击失败：{e.GetType().Name}: {e.Message}");
            }
        }
        else
        {
            foreach (var label in new[] { "每日签到", "签到领", "立即签到" })
            {
                var t = page.GetByText(label, new PageGetByTextOptions { Exact = false });
                try
                {
                    var clicked = false;
                    var count = Math.Min(await t.CountAsync().ConfigureAwait(false), 5);
                    for (var i = 0; i < count; i++)
                    {
                        if (!await t.Nth(i).IsVisibleAsync().ConfigureAwait(false)) continue;
                        await t.Nth(i).ClickAsync(new LocatorClickOptions { Timeout = 6000 })
                            .ConfigureAwait(false);
                        clicked = true;
                        break;
                    }
                    if (clicked) break;
                }
                catch { /* 下一个文案 */ }
            }
        }

        for (var i = 0; i < 16; i++)
        {
            var st = await SigninStateAsync(page).ConfigureAwait(false);
            if (JsonHelp.Flag(st, "found")) return true;
            await page.WaitForTimeoutAsync(400).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>
    /// 执行签到，返回 {status, detail}：already / clicked / failed。
    /// 面板打不开时重开一次（菜单是开合式的，偶尔第一次点只是关掉上次残留）。
    /// </summary>
    public static async Task<JsonObject> DoCheckinAsync(IPage page)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0)
            {
                Store.Log("  首次未找到签到弹窗，重新开合菜单后再试一次");
                await CloseSigninPanelAsync(page).ConfigureAwait(false);
                await page.WaitForTimeoutAsync(300).ConfigureAwait(false);
            }

            if (!await OpenSigninPanelAsync(page).ConfigureAwait(false))
            {
                try
                {
                    var body = await page.Locator("body").InnerTextAsync().ConfigureAwait(false);
                    var tail = body.Length > 600 ? body[^600..] : body;
                    Store.Log("  未找到签到按钮，面板尾部：" + tail.Replace("\n", " | ")[..Math.Min(350, tail.Length)]);
                }
                catch { /* 忽略 */ }
                continue;
            }

            var st = await SigninStateAsync(page).ConfigureAwait(false);
            Store.Log($"  签到按钮：{JsonHelp.Str(st, "text")} | disabled={JsonHelp.Flag(st, "disabled")} " +
                      $"| loading={JsonHelp.Flag(st, "loading")} | signed={JsonHelp.Flag(st, "signed")}");
            // 点击瞬间按钮会进入 is-loading（disabled=true 但并未成功），
            // 所以「已签到」只看 is-signed / 文案。
            if (JsonHelp.Flag(st, "signed") ||
                (JsonHelp.Flag(st, "disabled") && !JsonHelp.Flag(st, "loading")))
                return JsonHelp.Result("already", $"今日已签到（按钮：{JsonHelp.Str(st, "text")}）");

            var btn = page.Locator($"{SigninPanel} {SigninButton}").First;
            if (await btn.CountAsync().ConfigureAwait(false) == 0)
                btn = page.Locator(SigninButton).First;
            try
            {
                await btn.ClickAsync(new LocatorClickOptions { Timeout = 8000 }).ConfigureAwait(false);
                Store.Log("  已点击弹窗内「签到」按钮");
            }
            catch (Exception e)
            {
                return JsonHelp.Result("failed", $"签到按钮点击失败：{e.GetType().Name}: {e.Message}");
            }

            await page.WaitForTimeoutAsync(3000).ConfigureAwait(false);
            var after = await SigninStateAsync(page).ConfigureAwait(false);
            var toast = await LoginFlow.ReadToastAsync(page).ConfigureAwait(false);
            Store.Log($"  点击后按钮：{JsonHelp.Str(after, "text")} | disabled={JsonHelp.Flag(after, "disabled")} " +
                      $"| loading={JsonHelp.Flag(after, "loading")} | signed={JsonHelp.Flag(after, "signed")} | toast={toast}");
            if (toast.Contains("签到失败") || toast.Contains("已签到过") || toast.Contains("请勿重复"))
                return JsonHelp.Result("failed", $"站点提示：{toast}");
            if (JsonHelp.Flag(after, "signed"))
                return JsonHelp.Result("clicked", $"签到成功（按钮变为「{JsonHelp.Str(after, "text")}」）");
            if (toast.Contains("签到成功") || toast.Contains("领取成功") ||
                toast.Contains("已签到") || toast.Contains("签到完成"))
                return JsonHelp.Result("clicked", $"签到成功；提示：{toast}");
            if (await MenuSaysSignedAsync(page).ConfigureAwait(false))
                return JsonHelp.Result("clicked", "签到成功（菜单显示今日已签）");

            await page.WaitForTimeoutAsync(2500).ConfigureAwait(false);
            var after2 = await SigninStateAsync(page).ConfigureAwait(false);
            if (JsonHelp.Flag(after2, "signed"))
                return JsonHelp.Result("clicked", "签到成功（按钮状态已更新）");
            return JsonHelp.Result("failed", "已点击签到按钮，但未检测到「已签到」状态（详见日志/截图）");
        }

        if (await MenuSaysSignedAsync(page).ConfigureAwait(false))
            return JsonHelp.Result("already", "菜单显示今日已签，明日再来");
        return JsonHelp.Result("failed", "未找到签到弹窗内的签到按钮（面板文字已记入日志）");
    }
}
