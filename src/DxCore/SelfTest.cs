using System.Text.Json.Nodes;
using DxCore.Checkin;
using Microsoft.Playwright;

namespace DxCore;

/// <summary>
/// 纯逻辑自检入口（--mode selftest）：一行一条 JSON 请求，一行一条 JSON 响应。
/// 只覆盖不需要网络/密钥的解析与适配函数，供 tools/core_unit.py 与 Python 侧
/// ai_app 逐函数比对。迁移期这是最便宜的一致性证据。
/// </summary>
public static class SelfTest
{
    public static int Run()
    {
        var stdin = new StreamReader(Console.OpenStandardInput(), System.Text.Encoding.UTF8);
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false))
        {
            AutoFlush = true,
        };

        string? line;
        while ((line = stdin.ReadLine()) is not null)
        {
            line = line.Trim();
            if (line.Length == 0) continue;
            JsonObject resp;
            try
            {
                var req = JsonNode.Parse(line) as JsonObject ?? new JsonObject();
                var caseName = req["case"]?.GetValue<string>() ?? "";
                var payload = req["payload"];
                resp = new JsonObject
                {
                    ["case"] = caseName,
                    ["result"] = Dispatch(caseName, payload),
                    ["error"] = null,
                };
            }
            catch (Exception e)
            {
                resp = new JsonObject
                {
                    ["case"] = "",
                    ["result"] = null,
                    ["error"] = $"{e.GetType().Name}: {e.Message}",
                };
            }
            stdout.WriteLine(resp.ToJsonString(Protocol.Compact));
        }
        return 0;
    }

    private static JsonNode? Dispatch(string name, JsonNode? payload)
    {
        switch (name)
        {
            case "checkin_success_state":
            {
                var o = payload as JsonObject ?? new JsonObject();
                return CheckinRunner.SuccessState(o["result"] as JsonObject ?? new JsonObject(),
                    o["previous"] as JsonObject ?? new JsonObject(), DateTime.Now);
            }

            case "checkin_skip_today":
                return CheckinRunner.ShouldSkipToday(payload as JsonObject ?? new JsonObject(), DateTime.Now);

            case "normalise_base":
                return AiApp.NormaliseBase(AiApp.Str(payload));

            case "build_url":
            {
                var o = payload as JsonObject ?? new JsonObject();
                return AiApp.BuildUrl(AiApp.Str(o["base"]), AiApp.Str(o["path"]));
            }

            case "kind_of":
                return AiApp.KindOf(AiApp.Str(payload));

            case "model_list":
            {
                var arr = new JsonArray();
                foreach (var m in AiApp.ModelList(payload))
                    arr.Add(new JsonObject
                    {
                        ["name"] = AiApp.Str(m["name"]),
                        ["kind"] = AiApp.Str(m["kind"]),
                        ["desc"] = AiApp.Str(m["desc"]),
                    });
                return arr;
            }

            case "parse_size":
            {
                var (w, h) = AiApp.ParseSize(AiApp.Str(payload));
                return new JsonArray(w, h);
            }

            case "task_state":
            {
                var (state, progress) = AiApp.TaskState(payload);
                return new JsonObject { ["state"] = state, ["progress"] = progress.HasValue ? progress.Value : null };
            }

            case "is_ok_state":
                return AiApp.IsOkState(AiApp.Str(payload));

            case "is_fail_state":
                return AiApp.IsFailState(AiApp.Str(payload));

            case "task_id":
                return AiApp.TaskId(payload);

            case "media_urls":
            {
                var o = payload as JsonObject ?? new JsonObject();
                var arr = new JsonArray();
                foreach (var u in AiApp.MediaUrls(o["payload"], AiApp.Str(o["kind"]))) arr.Add(u);
                return arr;
            }

            case "balance_text":
                return AiApp.BalanceText(payload);

            case "guess_ext":
            {
                var o = payload as JsonObject ?? new JsonObject();
                return AiApp.GuessExt(AiApp.Str(o["kind"]), AiApp.Str(o["url"]), AiApp.Str(o["ct"]));
            }

            case "image_params":
            {
                var o = payload as JsonObject ?? new JsonObject();
                var urls = new List<string>();
                if (o["urls"] is JsonArray ua)
                    foreach (var u in ua) urls.Add(AiApp.Str(u));
                var (prms, notes) = AiApp.ImageParams(o["detail"], AiApp.Str(o["prompt"]),
                    urls, AiApp.Str(o["size"]));
                var noteArr = new JsonArray();
                foreach (var n in notes) noteArr.Add(n);
                return new JsonObject { ["params"] = prms, ["notes"] = noteArr };
            }

            case "usage_text":
                return AiApp.UsageText(payload);

            case "raise_http":
            {
                var o = payload as JsonObject ?? new JsonObject();
                var status = o["status"]?.GetValue<int>() ?? 0;
                var text = AiApp.Str(o["text"]);
                try
                {
                    AiApp.RaiseHttp(status, text);
                    return new JsonObject { ["kind"] = null, ["message"] = "" };
                }
                catch (AiError e)
                {
                    // base.Message 不含 advice，这里取原始消息
                    var raw = e.Message;
                    var idx = raw.IndexOf("\n\n", StringComparison.Ordinal);
                    if (idx > 0) raw = raw[..idx];
                    return new JsonObject { ["kind"] = e.Kind, ["message"] = raw };
                }
            }

            case "unwrap":
            {
                try
                {
                    AiApp.Unwrap(payload);
                    return new JsonObject { ["kind"] = null };
                }
                catch (AiError e)
                {
                    return new JsonObject { ["kind"] = e.Kind };
                }
            }

            case "browser_probe":
            {
                // 真实验证：能用系统 Edge 起持久化上下文并取到页面标题
                var o = payload as JsonObject ?? new JsonObject();
                var dir = AiApp.Str(o["profile"]);
                var headless = o["headless"]?.GetValue<bool>() ?? true;
                var url = AiApp.Str(o["url"]);
                try
                {
                    var ctx = Browser.LaunchPersistentAsync(dir, headless).GetAwaiter().GetResult();
                    try
                    {
                        var page = ctx.Pages.Count > 0 ? ctx.Pages[0] : ctx.NewPageAsync().GetAwaiter().GetResult();
                        page.GotoAsync(url).GetAwaiter().GetResult();
                        var title = page.TitleAsync().GetAwaiter().GetResult();
                        var ua = page.EvaluateAsync<string>("() => navigator.userAgent").GetAwaiter().GetResult();
                        return new JsonObject
                        {
                            ["ok"] = true,
                            ["title"] = title,
                            ["pages"] = ctx.Pages.Count,
                            ["ua"] = ua,
                        };
                    }
                    finally
                    {
                        ctx.CloseAsync().GetAwaiter().GetResult();
                    }
                }
                catch (Exception e)
                {
                    return new JsonObject { ["ok"] = false, ["error"] = $"{e.GetType().Name}: {e.Message}" };
                }
            }

            case "shop_safe":
                return ShopScraper.Safe(AiApp.Str(payload));

            case "shop_abs_url":
                return ShopScraper.AbsUrl(AiApp.Str(payload));

            case "shop_looks_like_image":
                return ShopScraper.LooksLikeImage(AiApp.Str(payload));

            case "shop_ext":
            {
                var o = payload as JsonObject ?? new JsonObject();
                return ShopScraper.Ext(AiApp.Str(o["url"]), AiApp.Str(o["ct"]));
            }

            case "shop_format_detail":
            {
                var o = payload as JsonObject ?? new JsonObject();
                var items = new List<ShopScraper.ShopItem>();
                if (o["items"] is JsonArray arr)
                    foreach (var it in arr)
                        items.Add(new ShopScraper.ShopItem(AiApp.Str(it), new List<string>()));
                return ShopScraper.FormatDetail(AiApp.Str(o["text"]), items, AiApp.Str(o["url"]));
            }

            case "shop_keyword_dir":
            {
                var o = payload as JsonObject ?? new JsonObject();
                return ShopScraper.KeywordDir(AiApp.Str(o["root"]), AiApp.Str(o["keyword"]));
            }

            // ------------------------------------------------ 全能助手
            case "toolbox_classify":
                return Toolbox.ClassifySite(AiApp.Str(payload));

            case "toolbox_site_name":
                return Toolbox.SiteName(AiApp.Str(payload));

            case "toolbox_sheet":
            {
                var o = payload as JsonObject ?? new JsonObject();
                var sheet = new RedeemSheet(ParseRows(o["rows"]), IntOr(o["code_col"], 0), IntOr(o["status_col"], 1));
                var codes = new JsonArray();
                for (var i = 0; i < sheet.DataRows; i++) codes.Add(sheet.Code(i));
                return new JsonObject
                {
                    ["headers"] = ToArr(sheet.Headers),
                    ["data_rows"] = sheet.DataRows,
                    ["codes"] = codes,
                    ["rows"] = ToArr2(sheet.Rows),
                };
            }

            case "toolbox_sheet_set":
            {
                var o = payload as JsonObject ?? new JsonObject();
                var sheet = new RedeemSheet(ParseRows(o["rows"]), IntOr(o["code_col"], 0), IntOr(o["status_col"], 1));
                sheet.SetStatus(IntOr(o["index"], 0), AiApp.Str(o["value"]));
                return ToArr2(sheet.Rows);
            }

            case "toolbox_read_table":
                return ToArr2(Toolbox.ReadTable(AiApp.Str((payload as JsonObject)?["path"])));

            case "toolbox_write_xlsx":
            {
                var o = payload as JsonObject ?? new JsonObject();
                var wrap = new List<int>();
                if (o["wrap_cols"] is JsonArray wa)
                    foreach (var w in wa) wrap.Add(IntOr(w, 0));
                var sheetName = AiApp.Str(o["sheet_name"]);
                Toolbox.WriteXlsx(AiApp.Str(o["path"]), ParseRows(o["rows"]),
                    sheetName.Length > 0 ? sheetName : "Sheet1", null, wrap);
                return new JsonObject { ["ok"] = true };
            }

            case "toolbox_write_csv":
            {
                var o = payload as JsonObject ?? new JsonObject();
                Toolbox.WriteCsv(AiApp.Str(o["path"]), ParseRows(o["rows"]));
                return new JsonObject { ["ok"] = true };
            }

            case "toolbox_js":
            {
                // 搬运后的 JS 必须与 Python 侧 toolbox_js.JS 逐字节一致
                var js = ToolboxJs.Js.Replace("\r\n", "\n").Trim();
                var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(js));
                return new JsonObject
                {
                    ["len"] = js.Length,
                    ["sha256"] = Convert.ToHexString(hash).ToLowerInvariant(),
                };
            }

            case "toolbox_inject":
            {
                // 真实验证：注入 JS 后 window.__U 各个入口都在
                var o = payload as JsonObject ?? new JsonObject();
                try
                {
                    var ctx = Browser.LaunchPersistentAsync(AiApp.Str(o["profile"]), true).GetAwaiter().GetResult();
                    try
                    {
                        var page = ctx.Pages.Count > 0 ? ctx.Pages[0] : ctx.NewPageAsync().GetAwaiter().GetResult();
                        page.GotoAsync(AiApp.Str(o["url"])).GetAwaiter().GetResult();
                        page.EvaluateAsync(ToolboxJs.Js).GetAwaiter().GetResult();
                        var info = page.EvaluateAsync<string>(
                            "() => JSON.stringify({v: window.__U.__v, site: window.__U.site(),"
                            + " siteName: window.__U.siteName(),"
                            + " hasQuery: typeof window.__U.query === 'function',"
                            + " hasTest: typeof window.__U.test === 'function',"
                            + " hasScan: typeof window.__U.xianyu.scan === 'function',"
                            + " hasBf: typeof window.__U.bf.start === 'function',"
                            + " test: window.__U.test()})").GetAwaiter().GetResult();
                        return new JsonObject { ["ok"] = true, ["info"] = JsonNode.Parse(info) };
                    }
                    finally
                    {
                        ctx.CloseAsync().GetAwaiter().GetResult();
                    }
                }
                catch (Exception e)
                {
                    return new JsonObject { ["ok"] = false, ["error"] = $"{e.GetType().Name}: {e.Message}" };
                }
            }

            // ------------------------------------------------ 验证码
            case "captcha_normalize":
                return Captcha.Normalize(AiApp.Str(payload));

            case "captcha_available":
                return Captcha.Available();

            case "captcha_prep":
            {
                var o = payload as JsonObject ?? new JsonObject();
                var png = File.ReadAllBytes(AiApp.Str(o["path"]));
                var (mode, bitDepth, colorType) = Captcha.PngInfo(png);
                var (graySha, tensorSha, w, h) = Captcha.PrepHashes(png);
                return new JsonObject
                {
                    ["mode"] = mode,
                    ["bit_depth"] = bitDepth,
                    ["color_type"] = colorType,
                    ["target_w"] = w,
                    ["target_h"] = h,
                    ["gray_sha256"] = graySha,
                    ["tensor_sha256"] = tensorSha,
                };
            }

            case "captcha_gray":
            {
                // 调试用：导出预处理后的灰度数组（base64），便于和 Pillow 逐像素对比
                var o = payload as JsonObject ?? new JsonObject();
                var png = File.ReadAllBytes(AiApp.Str(o["path"]));
                var (gray, w, h) = Captcha.PrepareGray(png);
                return new JsonObject
                {
                    ["w"] = w,
                    ["h"] = h,
                    ["b64"] = Convert.ToBase64String(gray),
                };
            }

            case "captcha_ocr":
            {
                var o = payload as JsonObject ?? new JsonObject();
                return Captcha.Classify(File.ReadAllBytes(AiApp.Str(o["path"])));
            }

            case "captcha_variants":
            {
                var o = payload as JsonObject ?? new JsonObject();
                var png = File.ReadAllBytes(AiApp.Str(o["path"]));
                var arr = new JsonArray();
                var raw = Captcha.Classify(png);
                arr.Add(new JsonObject { ["name"] = "raw", ["text"] = raw });
                foreach (var (vname, gray, vw, vh) in Captcha.Variants(png))
                    arr.Add(new JsonObject { ["name"] = vname, ["text"] = Captcha.ClassifyGray(gray, vw, vh) });
                return arr;
            }

            case "captcha_solve":
            {
                var o = payload as JsonObject ?? new JsonObject();
                var png = File.ReadAllBytes(AiApp.Str(o["path"]));
                return new JsonObject
                {
                    ["one"] = Captcha.OcrOne(png),
                    ["solve"] = Captcha.Solve(png),
                };
            }

            case "schedule_text":
            {
                var o = payload as JsonObject ?? new JsonObject();
                return Scheduler.ScheduleText(AiApp.Str(o["raw"]));
            }

            default:
                throw new ArgumentException($"未知 case：{name}");
        }
    }

    private static int IntOr(JsonNode? n, int fallback)
        => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : fallback;

    private static List<IReadOnlyList<string>> ParseRows(JsonNode? n)
    {
        var rows = new List<IReadOnlyList<string>>();
        if (n is not JsonArray arr) return rows;
        foreach (var r in arr)
        {
            var row = new List<string>();
            if (r is JsonArray ca)
            {
                foreach (var c in ca) row.Add(AiApp.Str(c));
            }
            rows.Add(row);
        }
        return rows;
    }

    private static JsonArray ToArr(IEnumerable<string> cells)
    {
        var arr = new JsonArray();
        foreach (var c in cells) arr.Add(c);
        return arr;
    }

    private static JsonArray ToArr2(IEnumerable<IEnumerable<string>> rows)
    {
        var arr = new JsonArray();
        foreach (var r in rows) arr.Add(ToArr(r));
        return arr;
    }
}
