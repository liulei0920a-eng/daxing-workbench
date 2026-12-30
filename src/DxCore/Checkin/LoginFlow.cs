using Microsoft.Playwright;

namespace DxCore.Checkin;

/// <summary>
/// 登录流程：判定是否已登录、读站点提示、勾协议、刷新验证码、密码登录（含 OCR 重试）、
/// 关闭登录后的公告弹窗。全部只操作页面，不碰配置也不写状态。
///
/// 重试策略是这里最要紧的部分：验证码失败换一张重试，但「密码错误 / 账号不存在 / 已锁定」
/// 这类错误立刻停手，否则会把账号刷进风控。
/// </summary>
internal static class LoginFlow
{
    /// <summary>登录成功的判据：登录按钮消失，且右上角功能菜单出现。</summary>
    public static async Task<bool> IsLoggedInAsync(IPage page)
    {
        try
        {
            await page.WaitForFunctionAsync("""
                () => !!document.querySelector('button.denglu-trigger')
                   || !!document.querySelector('button.action-menu-trigger')
                """, new PageWaitForFunctionOptions { Timeout = 10000 }).ConfigureAwait(false);
        }
        catch { return false; }
        try
        {
            foreach (var sel in new[] { "button.denglu-trigger", ".visitor-login-button" })
            {
                var loc = page.Locator(sel);
                if (await loc.CountAsync().ConfigureAwait(false) > 0 &&
                    await loc.First.IsVisibleAsync().ConfigureAwait(false))
                    return false;
            }
            return true;
        }
        catch { return false; }
    }

    private static readonly string[] ToastSelectors =
    {
        "[role=alert]", ".el-message", ".el-message--error",
        "[class*=toast]", "[class*=Toast]", "[class*=tishi]",
        "[class*=toast-message]", ".ant-message-notice",
    };

    /// <summary>站点常年挂着的宣传文案，不算「提示」，混进来会让失败判断失真。</summary>
    private static readonly string[] ToastIgnore =
    {
        "登录后查看价格", "注册即领", "还没有账号", "以实际到账为准",
        "欢迎回来", "免费开用", "AI 绘画", "AI 视频", "AI 对话",
        "用户协议", "隐私政策", "忘记自己的账号", "立即登录",
    };

    public static async Task<string> ReadToastAsync(IPage page)
    {
        var found = new List<string>();
        foreach (var s in ToastSelectors)
        {
            try
            {
                var els = await page.Locator(s).AllAsync().ConfigureAwait(false);
                foreach (var e in els.Take(5))
                {
                    if (!await e.IsVisibleAsync().ConfigureAwait(false)) continue;
                    var t = (await e.InnerTextAsync(new LocatorInnerTextOptions { Timeout = 800 })
                        .ConfigureAwait(false)).Trim().Replace("\n", " ");
                    if (t.Length > 0 && t.Length < 80 &&
                        !ToastIgnore.Any(k => t.Contains(k)) && !found.Contains(t))
                        found.Add(t);
                }
            }
            catch { /*  selector 不存在 */ }
        }
        return string.Join(" | ", found.Take(4));
    }

    private static readonly string[] AgreementSelectors =
    {
        "label.agreement-checkbox input[type=checkbox]",
        "input.checkbox-input",
        ".login-agreement input[type=checkbox]",
    };

    /// <summary>
    /// 勾选用户协议。站点用的是自定义方框，直接 click() 有时不触发框架的绑定，
    /// 所以先试原生 checked 判断 + JS click，再退回点可见的方框。
    /// </summary>
    public static async Task<bool> EnsureAgreementAsync(IPage page)
    {
        foreach (var sel in AgreementSelectors)
        {
            var loc = page.Locator(sel);
            try
            {
                if (await loc.CountAsync().ConfigureAwait(false) == 0) continue;
                var el = loc.First;
                if (!await el.EvaluateAsync<bool>("e => e.checked").ConfigureAwait(false))
                {
                    await el.EvaluateAsync("e => e.click()").ConfigureAwait(false);
                    await page.WaitForTimeoutAsync(150).ConfigureAwait(false);
                }
                if (await el.EvaluateAsync<bool>("e => e.checked").ConfigureAwait(false))
                    return true;
                try
                {
                    await page.Locator("label.agreement-checkbox .checkbox-custom")
                        .ClickAsync(new LocatorClickOptions { Timeout = 2500 }).ConfigureAwait(false);
                    await page.WaitForTimeoutAsync(150).ConfigureAwait(false);
                    if (await el.EvaluateAsync<bool>("e => e.checked").ConfigureAwait(false))
                        return true;
                }
                catch { /* 自定义方框可能不存在 */ }
            }
            catch (Exception e)
            {
                Store.Log($"  协议勾选({sel})异常：{e.GetType().Name}: {e.Message}");
            }
        }
        Store.Log("  警告：协议勾选失败（登录会被网站拒绝）");
        return false;
    }

    /// <summary>点刷新，等到 src 变化且是 data:image 再返回；拿不到就返回 null。</summary>
    private static async Task<string?> RefreshCaptchaAsync(
        IPage page, ILocator imgEl, ILocator refreshEl, string? oldSrc)
    {
        try
        {
            await refreshEl.ClickAsync(new LocatorClickOptions { Timeout = 4000 }).ConfigureAwait(false);
        }
        catch { return null; }
        for (var i = 0; i < 20; i++)
        {
            await page.WaitForTimeoutAsync(250).ConfigureAwait(false);
            try
            {
                var src = await imgEl.GetAttributeAsync("src",
                    new LocatorGetAttributeOptions { Timeout = 3000 }).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(src) && src != oldSrc && src.StartsWith("data:image"))
                    return src;
            }
            catch { /* 图片还没刷新出来 */ }
        }
        return null;
    }

    /// <summary>
    /// 密码登录。最多 maxRetry 次，每次一张验证码；
    /// 遇到「密码错误」这类非验证码错误立即返回 false，不再重试。
    /// OCR 模型缺失时抛 <see cref="OcrUnavailable"/>，由上层转成账号级失败原因。
    /// </summary>
    public static async Task<bool> DoLoginAsync(IPage page, string username, string password, int maxRetry)
    {
        await page.Locator("button.denglu-trigger")
            .ClickAsync(new LocatorClickOptions { Timeout = 10000 }).ConfigureAwait(false);
        await page.WaitForTimeoutAsync(900).ConfigureAwait(false);
        await page.GetByText("密码登录", new PageGetByTextOptions { Exact = true }).First
            .ClickAsync(new LocatorClickOptions { Timeout = 8000 }).ConfigureAwait(false);
        await page.WaitForTimeoutAsync(700).ConfigureAwait(false);

        await page.Locator("input[name=\"username\"]").FillAsync(username).ConfigureAwait(false);
        await page.Locator("input[name=\"password\"]").FillAsync(password).ConfigureAwait(false);

        if (!await EnsureAgreementAsync(page).ConfigureAwait(false))
            Store.Log("  初始协议勾选失败，会在每次提交前重试");

        var capInput = page.Locator("input[placeholder*=\"图中数字\"]");
        var imgEl = page.Locator(".tuxing-yzm-img img");
        var refreshEl = page.Locator(".tuxing-yzm-img");

        string? src = null;
        for (var attempt = 1; attempt <= maxRetry; attempt++)
        {
            try
            {
                if (src is null)
                    src = await imgEl.GetAttributeAsync("src",
                        new LocatorGetAttributeOptions { Timeout = 6000 }).ConfigureAwait(false);
                if (string.IsNullOrEmpty(src) || !src.StartsWith("data:image"))
                {
                    Store.Log($"  [{attempt}] 验证码图片未取到，换一张");
                    src = await RefreshCaptchaAsync(page, imgEl, refreshEl, src).ConfigureAwait(false);
                    continue;
                }

                var png = Convert.FromBase64String(src.Split(',', 2)[1]);
                var ans = Captcha.Solve(png);
                if (string.IsNullOrEmpty(ans))
                {
                    Store.Log($"  [{attempt}] OCR 无把握 → 换一张");
                    src = await RefreshCaptchaAsync(page, imgEl, refreshEl, src).ConfigureAwait(false);
                    continue;
                }

                await capInput.FillAsync(ans).ConfigureAwait(false);
                if (!await EnsureAgreementAsync(page).ConfigureAwait(false))
                {
                    Store.Log($"  [{attempt}] 协议未勾选，跳过本次提交并换一张验证码");
                    src = await RefreshCaptchaAsync(page, imgEl, refreshEl, src).ConfigureAwait(false);
                    continue;
                }
                await page.Locator("button.login-submit-btn").ClickAsync().ConfigureAwait(false);
                Store.Log($"  [{attempt}] 提交登录（验证码 {ans}，协议已勾选）");
                await page.WaitForTimeoutAsync(2600).ConfigureAwait(false);

                if (await IsLoggedInAsync(page).ConfigureAwait(false))
                {
                    Store.Log("  登录成功 ✔");
                    return true;
                }

                var toast = await ReadToastAsync(page).ConfigureAwait(false);
                Store.Log($"  [{attempt}] 未通过，提示：{(toast.Length > 0 ? toast : "(无)")}");
                if (toast.Contains("协议") || toast.Contains("勾选") || toast.Contains("同意"))
                {
                    Store.Log("  网站提示需要勾选协议 → 立即重新勾选");
                    await EnsureAgreementAsync(page).ConfigureAwait(false);
                }
                // 非验证码失败不重试，避免账号被锁
                var fatal = new[]
                {
                    "密码错误", "账号或密码", "账号不存在", "用户不存在", "不存在",
                    "已被锁定", "锁定", "禁用", "封禁", "次数过多", "请稍后",
                };
                if (toast.Length > 0 && fatal.Any(k => toast.Contains(k)))
                {
                    Store.Log("  检测到非验证码错误，停止重试，请检查账号密码");
                    return false;
                }
                Store.Log("  → 换一张验证码");
                src = await RefreshCaptchaAsync(page, imgEl, refreshEl, src).ConfigureAwait(false);
            }
            catch (OcrUnavailable)
            {
                throw;
            }
            catch (Exception e)
            {
                Store.Log($"  [{attempt}] 异常：{e.GetType().Name}: {e.Message}");
                src = await RefreshCaptchaAsync(page, imgEl, refreshEl, src).ConfigureAwait(false);
            }
        }
        return false;
    }

    private static readonly string[] OverlaySelectors =
    {
        ".announcement-overlay", "[class*=announcement-overlay]",
        "[class*=gonggao-overlay]", "[class*=ad-overlay]", "[class*=popup-overlay]",
    };

    /// <summary>
    /// 关闭公告 / 广告弹窗。遮罩会挡住点击，签到前必须清掉。
    /// 先试着点关闭按钮，点不掉就直接把节点删了并恢复 body 滚动。
    /// </summary>
    public static async Task<int> DismissOverlaysAsync(IPage page)
    {
        var closed = 0;
        for (var round = 0; round < 5; round++)
        {
            var handled = false;
            foreach (var sel in OverlaySelectors)
            {
                var ov = page.Locator(sel);
                try
                {
                    if (await ov.CountAsync().ConfigureAwait(false) == 0 ||
                        !await ov.First.IsVisibleAsync().ConfigureAwait(false)) continue;

                    var candidates = new[]
                    {
                        ov.First.Locator("button.announcement-close"),
                        ov.First.Locator("[class*=close]"),
                        ov.First.Locator("button").First,
                    };
                    foreach (var btn in candidates)
                    {
                        try
                        {
                            if (await btn.CountAsync().ConfigureAwait(false) == 0) continue;
                            try
                            {
                                await btn.First.ClickAsync(new LocatorClickOptions { Timeout = 2500 })
                                    .ConfigureAwait(false);
                            }
                            catch
                            {
                                await btn.First.EvaluateAsync("e => e.click()").ConfigureAwait(false);
                            }
                            await page.WaitForTimeoutAsync(350).ConfigureAwait(false);
                            if (await ov.CountAsync().ConfigureAwait(false) == 0 ||
                                !await ov.First.IsVisibleAsync().ConfigureAwait(false))
                            {
                                closed++;
                                handled = true;
                                Store.Log($"  已关闭页面弹窗（{sel}）");
                                break;
                            }
                        }
                        catch { /* 下一个候选 */ }
                    }
                    if (handled) break;
                    try
                    {
                        await page.EvaluateAsync("""
                            () => {
                              document.querySelectorAll(
                                '.announcement-overlay,[class*=ad-overlay],[class*=popup-overlay]'
                              ).forEach(e => e.remove());
                              document.body.style.overflow = '';
                            }
                            """).ConfigureAwait(false);
                        closed++;
                        handled = true;
                        Store.Log("  已移除残留的弹窗遮罩");
                    }
                    catch { /* 忽略 */ }
                }
                catch { /* 忽略 */ }
                if (handled) break;
            }
            if (!handled) break;
        }
        return closed;
    }
}
