"""DxCore 内核冒烟测试：验证 JSONL 协议与已迁移的域。

用法：
    python tools/core_smoke.py                      # 测 DxCore（默认 Debug 产物）
    python tools/core_smoke.py --exe <内核路径>      # 指定内核

退出码 0 = 全过；非 0 = 有失败项。
"""
import json
import os
import queue
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_EXE = ROOT / "src" / "DxCore" / "bin" / "Debug" / "net10.0" / "DxCore.exe"


class Backend:
    def __init__(self, exe: str, isolated: bool = True):
        env = dict(os.environ)
        self.sandbox = None
        if isolated:
            # 关键：APPDATA 指到临时目录，测试绝不碰真实配置
            self.sandbox = tempfile.mkdtemp(prefix="dx_core_")
            env["APPDATA"] = self.sandbox
            # 计划任务只在内存里模拟，绝不改用户机器上的 DailyCheckin 任务
            env["DXB_SCHEDULER_TEST"] = "1"
            # DxCore 的 OCR 模型不在仓库里；测试时指向 venv 里 ddddocr 自带的那份，
            # 这样双内核的 checkin.get.ocr_ok 才有可比性。Python 内核不读这个变量。
            try:
                import ddddocr
                model = Path(ddddocr.__file__).parent / "common_old.onnx"
                if model.exists():
                    env["DXB_OCR_MODEL"] = str(model)
            except Exception:
                pass
        self.proc = subprocess.Popen(
            [exe, "--mode", "serve"],
            cwd=str(ROOT), stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            stderr=subprocess.PIPE, text=True, encoding="utf-8", errors="replace",
            env=env, bufsize=1, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
        self.events = queue.Queue()
        self.responses = {}
        self.cv = threading.Condition()
        self.ready = threading.Event()
        self.logs = []
        self.non_protocol = []
        self.stderr_lines = []
        threading.Thread(target=self._read, daemon=True).start()
        threading.Thread(target=self._drain_stderr, daemon=True).start()
        if not self.ready.wait(30):
            tail = "\n".join(self.stderr_lines[-20:])
            raise RuntimeError(f"内核 30 秒未就绪\nstderr:\n{tail}")

    def _read(self):
        for line in self.proc.stdout:
            line = line.strip()
            if not line:
                continue
            try:
                obj = json.loads(line)
            except json.JSONDecodeError:
                self.non_protocol.append(line[:200])
                continue
            if obj.get("event"):
                name = obj["event"]
                if name == "ready":
                    self.ready.set()
                if name == "log":
                    self.logs.append((obj.get("data") or {}).get("line", ""))
                self.events.put(obj)
                continue
            with self.cv:
                self.responses[obj.get("id")] = obj
                self.cv.notify_all()

    def _drain_stderr(self):
        try:
            for line in self.proc.stderr:
                self.stderr_lines.append(line.rstrip())
                if len(self.stderr_lines) > 2000:
                    del self.stderr_lines[:500]
        except Exception:
            pass

    def send(self, rid, method, params=None):
        payload = {"id": rid, "method": method}
        if params is not None:
            payload["params"] = params
        self.proc.stdin.write(json.dumps(payload, ensure_ascii=False) + "\n")
        self.proc.stdin.flush()

    def call(self, rid, method, params=None, timeout=30):
        self.send(rid, method, params)
        with self.cv:
            end = time.time() + timeout
            while rid not in self.responses and time.time() < end:
                self.cv.wait(0.2)
            return self.responses.pop(rid, None)

    def wait_job(self, timeout=180):
        """等 job.done / job.failed / job.cancelled，返回 (kind, payload)。"""
        job = None
        end = time.time() + timeout
        while time.time() < end:
            try:
                ev = self.events.get(timeout=0.5)
            except queue.Empty:
                continue
            name = ev.get("event")
            data = ev.get("data") or {}
            if name == "job.progress" and job in (None, data.get("job")):
                job = data.get("job")
                continue
            if name in ("job.done", "job.failed", "job.cancelled"):
                if job is not None and data.get("job") != job:
                    continue
                return name, data
        return "timeout", {}

    def close(self):
        try:
            self.proc.stdin.close()
        except Exception:
            pass
        try:
            self.proc.wait(20)
        except Exception:
            self.proc.kill()
        if self.sandbox:
            shutil.rmtree(self.sandbox, ignore_errors=True)
            self.sandbox = None


results = []


def check(name, ok, detail=""):
    results.append((name, bool(ok), detail))
    print(("  PASS  " if ok else "  FAIL  ") + name + (f"  [{detail}]" if detail and not ok else ""))


def err_of(resp):
    if not resp:
        return "no response"
    err = resp.get("error")
    if not err:
        return ""
    return str(err.get("message") or "")[:200]


def main() -> int:
    exe = str(DEFAULT_EXE)
    if "--exe" in sys.argv:
        exe = sys.argv[sys.argv.index("--exe") + 1]
    if not Path(exe).is_file():
        print(f"找不到内核：{exe}")
        return 2
    be = Backend(exe)

    try:
        print(f"== 内核：{exe} ==")
        print("== 协议基础 ==")
        r = be.call(1, "sys.ping")
        check("sys.ping", r and r.get("result", {}).get("pong") is True, str(r)[:200])
        check("sys.ping 带 protocol", r and r.get("result", {}).get("protocol") == 1, str(r)[:200])
        check("sys.ping 带 pid", r and isinstance(r.get("result", {}).get("pid"), int), str(r)[:200])

        r = be.call(2, "sys.version")
        check("sys.version", r and r.get("result", {}).get("version"), str(r)[:200])
        check("sys.version 有 build", r and r.get("result", {}).get("build"), str(r)[:200])

        r = be.call(3, "sys.paths")
        p = (r or {}).get("result") or {}
        check("sys.paths 五项齐全",
              all(k in p for k in ("app_dir", "config", "log", "profiles", "state")), str(p)[:200])

        print("== 未知方法 / 错误码 ==")
        r = be.call(4, "nope.nothing")
        check("未知方法返回 unknown_method",
              r and (r.get("error") or {}).get("code") == "unknown_method", str(r)[:200])
        r = be.call(5, "sys.openPath", {})
        check("缺参数报错", r and r.get("error") is not None, str(r)[:200])
        r = be.call(6, "sys.openPath", {"path": "Z:\\不存在的路径\\x"})
        check("路径不存在报错", r and r.get("error") is not None, str(r)[:200])

        r = be.call(900, 123)
        check("非字符串 method 返回 bad_request",
              (r.get("error") or {}).get("code") == "bad_request", str(r)[:200])
        r = be.call(901, "")
        check("空 method 返回 bad_request",
              (r.get("error") or {}).get("code") == "bad_request", str(r)[:200])
        r = be.call(902, "config.get", [1])
        check("非对象 params 返回 bad_request",
              (r.get("error") or {}).get("code") == "bad_request", str(r)[:200])
        r = be.call(903, "sys.openPath", {})
        check("参数缺失返回 invalid_arg",
              (r.get("error") or {}).get("code") == "invalid_arg", str(r)[:200])

        print("== config ==")
        r = be.call(10, "config.get")
        cfg = (r or {}).get("result", {}).get("config", {})
        check("config.get 返回配置", bool(cfg), str(r)[:200])
        check("config.get 默认字段齐全",
              all(k in cfg for k in ("accounts", "shop", "gallery", "update", "ai", "toolbox")),
              str(list(cfg.keys())))
        check("config.get 有 password_set 标记",
              "password_set" in (cfg.get("shop") or {}), str(cfg.get("shop"))[:200])
        check("config.get 不泄露密文",
              not (cfg.get("shop") or {}).get("password")
              and not (cfg.get("ai") or {}).get("key"), str(cfg)[:200])
        check("config.get 默认值正确",
              cfg.get("hour") == 9 and cfg.get("minute") == 0
              and (cfg.get("gallery") or {}).get("ui", {}).get("thumb") == 128,
              f"hour={cfg.get('hour')} thumb={(cfg.get('gallery') or {}).get('ui', {}).get('thumb')}")

        print("== config.save 落盘与回读 ==")
        r = be.call(11, "config.save", {"config": {"hour": 7, "minute": 15,
                                                  "show_log": True,
                                                  "gallery": {"ui": {"thumb": 200}}}})
        check("config.save", r and not err_of(r), err_of(r))
        r = be.call(12, "config.get")
        c2 = (r or {}).get("result", {}).get("config", {})
        check("config.save 标量生效",
              c2.get("hour") == 7 and c2.get("minute") == 15 and c2.get("show_log") is True,
              str({k: c2.get(k) for k in ("hour", "minute", "show_log")}))
        check("config.save 深层合并生效",
              (c2.get("gallery") or {}).get("ui", {}).get("thumb") == 200,
              str((c2.get("gallery") or {}).get("ui")))
        check("config.save 未传字段不被清空",
              (c2.get("shop") or {}).get("batch_size") == 3
              and (c2.get("ai") or {}).get("base", "").startswith("https://"),
              str((c2.get("shop") or {}).get("batch_size")))

        print("== 中文参数往返（UTF-8 无 BOM）==")
        r = be.call(13, "config.save", {"config": {"shop": {"keywords": ["测试关键词", "中文②"]}}})
        check("中文参数写入", r and not err_of(r), err_of(r))
        r = be.call(14, "config.get")
        kw = ((r or {}).get("result", {}).get("config", {}).get("shop") or {}).get("keywords")
        check("中文参数回读一致", kw == ["测试关键词", "中文②"], str(kw))

        print("== log ==")
        r = be.call(20, "log.tail", {"lines": 50})
        lines = ((r or {}).get("result") or {}).get("lines")
        check("log.tail 返回数组", isinstance(lines, list), str(r)[:200])
        check("log.tail 有内容", isinstance(lines, list) and len(lines) > 0, str(len(lines or [])))
        r = be.call(21, "log.clear")
        check("log.clear", r and (r.get("result") or {}).get("ok") is True, str(r)[:200])
        r = be.call(22, "log.tail", {"lines": 50})
        lines2 = ((r or {}).get("result") or {}).get("lines")
        check("log.clear 后为空", isinstance(lines2, list) and len(lines2) <= 2, str(lines2)[:200])

        print("== job ==")
        r = be.call(30, "job.list")
        check("job.list 返回数组", isinstance((r or {}).get("result", {}).get("jobs"), list), str(r)[:200])
        r = be.call(31, "job.cancel", {"job": "j999"})
        check("job.cancel 未知任务报错", r and r.get("error") is not None, str(r)[:200])

        print("== 事件与日志转发 ==")
        check("ready 事件已收到", be.ready.is_set())
        check("log 事件已转发", len(be.logs) > 0, str(len(be.logs)))
        check("stdout 无非协议输出", len(be.non_protocol) == 0, str(be.non_protocol[:3]))

        print("== 保序（先 save 后 get）==")
        be.send(40, "config.save", {"config": {"hour": 11}})
        be.send(41, "config.get")
        with be.cv:
            end = time.time() + 20
            while (40 not in be.responses or 41 not in be.responses) and time.time() < end:
                be.cv.wait(0.2)
            r40 = be.responses.pop(40, None)
            r41 = be.responses.pop(41, None)
        got = ((r41 or {}).get("result", {}).get("config") or {}).get("hour")
        check("保序：save 后 get 读到新值", got == 11, f"hour={got}")

        print("== config 导出 / 导入 ==")
        exp = Path(be.sandbox or tempfile.gettempdir()) / "cfg_export.json"
        r = be.call(42, "config.export", {"path": str(exp), "includeSecrets": False})
        res = (r or {}).get("result") or {}
        check("config.export", r and not err_of(r) and exp.exists(), err_of(r))
        check("config.export 不含密钥",
              res.get("includes_secrets") is False, str(res)[:200])
        if exp.exists():
            obj = json.loads(exp.read_text(encoding="utf-8"))
            check("导出文件结构正确",
                  obj.get("_app") and obj.get("_format") == 1 and isinstance(obj.get("config"), dict),
                  str(list(obj.keys())))
            check("导出文件脱敏",
                  not (obj.get("config", {}).get("shop") or {}).get("password"),
                  str(obj.get("config", {}).get("shop"))[:200])
        r = be.call(43, "config.import", {"path": str(exp)})
        check("config.import", r and not err_of(r), err_of(r))
        imp = (r or {}).get("result") or {}
        check("config.import 回传配置", isinstance(imp.get("config"), dict), str(imp)[:200])
        check("config.import 保留本机缓存字段",
              isinstance((imp.get("config") or {}).get("ai", {}).get("models_cache"), list),
              str((imp.get("config") or {}).get("ai", {}))[:200])

        print("== 产品图：真实文件操作 ==")
        gal = Path(tempfile.mkdtemp(prefix="dx_gal_"))
        try:
            from PIL import Image
            for i in range(3):
                Image.new("RGB", (60, 40), (30 * i, 90, 160)).save(gal / f"p{i}.png")
            sub = gal / "子目录"
            sub.mkdir()
            Image.new("RGB", (10, 10), (1, 2, 3)).save(sub / "s0.png")

            r = be.call(60, "gallery.addRoot", {"path": str(gal)})
            check("gallery.addRoot", r and (r.get("result") or {}).get("ok") is True, str(r)[:200])
            r = be.call(61, "gallery.addRoot", {"path": str(gal)})
            check("gallery.addRoot 重复不报错",
                  r and (r.get("result") or {}).get("duplicated") is True, str(r)[:200])

            r = be.call(62, "gallery.tree")
            roots = ((r or {}).get("result") or {}).get("roots") or []
            node = next((x for x in roots if x["path"] == str(gal)), None)
            check("gallery.tree 根节点", node is not None, str(roots)[:200])
            check("gallery.tree 统计图片数（不含子目录）",
                  node and node.get("count") == 3, str(node)[:200])
            check("gallery.tree 一级子目录",
                  node and len(node.get("children") or []) == 1
                  and node["children"][0]["name"] == "子目录", str(node)[:300])

            r = be.call(63, "gallery.images", {"folder": str(gal)})
            items = ((r or {}).get("result") or {}).get("items") or []
            check("gallery.images", len(items) == 3, str(len(items)))
            check("gallery.images 按名排序",
                  [x["name"] for x in items] == ["p0.png", "p1.png", "p2.png"],
                  str([x["name"] for x in items]))
            check("gallery.images 带 size/mtime",
                  all(x.get("size", 0) > 0 and x.get("mtime", 0) > 0 for x in items), str(items[:1])[:200])

            r = be.call(64, "gallery.images", {"folder": str(gal), "recursive": True})
            rec = ((r or {}).get("result") or {}).get("items") or []
            check("gallery.images 递归", len(rec) == 4, str(len(rec)))

            target = items[0]["path"] if items else ""
            r = be.call(65, "gallery.note", {"path": target, "text": "主图 9.9"})
            check("gallery.note", r and (r.get("result") or {}).get("ok") is True, str(r)[:200])
            check("gallery.note 返回计数",
                  (r or {}).get("result", {}).get("notes_count") == 1, str(r)[:200])

            r = be.call(66, "gallery.info", {"path": target})
            info = (r or {}).get("result") or {}
            check("gallery.info 尺寸", info.get("width") == 60 and info.get("height") == 40, str(info)[:200])
            check("gallery.info 格式", info.get("format") == "PNG", str(info.get("format")))
            check("gallery.info 带备注", info.get("note") == "主图 9.9", str(info.get("note")))

            r = be.call(67, "gallery.rename", {"path": target, "name": "改名后"})
            newp = (r or {}).get("result", {}).get("path", "")
            check("gallery.rename", newp.endswith("改名后.png") and Path(newp).exists(), newp)

            r = be.call(68, "gallery.images", {"folder": str(gal)})
            items2 = ((r or {}).get("result") or {}).get("items") or []
            check("备注跟随改名",
                  any(x["note"] == "主图 9.9" for x in items2),
                  str([x["note"] for x in items2]))

            r = be.call(69, "gallery.rename", {"path": newp, "name": "p1"})
            check("gallery.rename 重名被拒", r and r.get("error") is not None, str(r)[:200])

            dest = gal / "另存.png"
            r = be.call(70, "gallery.saveAs", {"path": newp, "dest": str(dest)})
            check("gallery.saveAs", r and not err_of(r) and dest.exists(), err_of(r))

            other = Path(tempfile.mkdtemp(prefix="dx_src_"))
            Image.new("RGB", (20, 20), (9, 9, 9)).save(other / "q.png")
            r = be.call(71, "gallery.import", {"folder": str(gal), "paths": [str(other / "q.png")]})
            check("gallery.import", (r or {}).get("result", {}).get("ok") == 1, str(r)[:200])
            r = be.call(72, "gallery.import", {"folder": str(gal), "paths": [str(other / "q.png")]})
            check("gallery.import 重名自动加后缀",
                  (r or {}).get("result", {}).get("ok") == 1
                  and (gal / "q_1.png").exists(), str(r)[:200])
            r = be.call(73, "gallery.importFolder",
                        {"folder": str(gal), "source": str(other)})
            check("gallery.importFolder",
                  (r or {}).get("result", {}).get("total") == 1, str(r)[:200])

            r = be.call(74, "gallery.get")
            g = (r or {}).get("result") or {}
            check("gallery.get 返回 roots", len(g.get("roots") or []) == 1, str(g)[:200])
            # 前面 config.save 已把 thumb 设成 200，这里验证回读一致
            check("gallery.get 回读 ui",
                  (g.get("ui") or {}).get("thumb") == 200, str(g.get("ui")))
            check("gallery.get 带 image_models", isinstance(g.get("image_models"), list), str(g)[:200])

            def ui_of(resp):
                return ((resp or {}).get("result") or {}).get("ui") or {}

            r = be.call(75, "gallery.setUi", {"thumb": 200})
            check("gallery.setUi", ui_of(r).get("thumb") == 200, f"{err_of(r)} {str(r)[:200]}")
            r = be.call(76, "gallery.setUi", {"thumb": 9999})
            check("gallery.setUi 上限夹到 360", ui_of(r).get("thumb") == 360, f"{err_of(r)} {str(r)[:200]}")
            r = be.call(77, "gallery.setUi", {"thumb": 1})
            check("gallery.setUi 下限夹到 80", ui_of(r).get("thumb") == 80, f"{err_of(r)} {str(r)[:200]}")

            r = be.call(78, "gallery.setAi", {"model": "gpt-image-1", "size": "1024x1024"})
            ai = ((r or {}).get("result") or {}).get("ai") or {}
            check("gallery.setAi", ai.get("model") == "gpt-image-1" and ai.get("size") == "1024x1024",
                  f"{err_of(r)} {str(r)[:200]}")

            r = be.call(79, "gallery.delete", {"paths": [str(dest)]})
            check("gallery.delete 移入回收站",
                  r and (r.get("result") or {}).get("ok") is True and not dest.exists(), str(r)[:200])

            r = be.call(80, "gallery.removeRoot", {"path": str(gal)})
            check("gallery.removeRoot",
                  r and (r.get("result") or {}).get("ok") is True
                  and len((r.get("result") or {}).get("roots") or []) == 0, str(r)[:200])
            check("gallery.removeRoot 不删文件", gal.exists() and len(list(gal.glob("*.png"))) > 0,
                  str(len(list(gal.glob("*.png")))))

            r = be.call(81, "gallery.images", {"folder": "Z:\\不存在"})
            check("gallery.images 目录不存在报错", r and r.get("error") is not None, str(r)[:200])
            r = be.call(82, "gallery.info", {"path": "Z:\\不存在.png"})
            check("gallery.info 文件不存在报错", r and r.get("error") is not None, str(r)[:200])

            shutil.rmtree(other, ignore_errors=True)
        finally:
            shutil.rmtree(gal, ignore_errors=True)

        print("== AI 应用（不联网部分）==")
        r = be.call(90, "ai.get")
        aig = (r or {}).get("result") or {}
        check("ai.get", r and not err_of(r), err_of(r))
        check("ai.get 字段齐全",
              all(k in aig for k in ("base", "key_set", "output_dir", "system_prompt",
                                     "temperature", "chat_model", "image_model",
                                     "video_model", "audio_model", "models",
                                     "balance_text", "default_out", "galleries")),
              str(list(aig.keys())))
        check("ai.get 默认 base", aig.get("base") == "https://api.lk888.ai/api", str(aig.get("base")))
        check("ai.get 默认温度", aig.get("temperature") == 0.7, str(aig.get("temperature")))
        check("ai.get 未设 Key", aig.get("key_set") is False, str(aig.get("key_set")))
        check("ai.get galleries 四类齐全",
              all(k in (aig.get("galleries") or {}) for k in ("image", "video", "audio", "chat")),
              str(aig.get("galleries")))

        r = be.call(91, "ai.save", {"base": "https://api.lk888.ai/api/v1",
                                   "system_prompt": "测试提示词", "temperature": 5.0,
                                   "chat_model": "gpt-4o", "image_model": "dall-e-3"})
        check("ai.save", r and not err_of(r), err_of(r))
        saved = (r or {}).get("result") or {}
        check("ai.save 温度夹到 2.0", saved.get("temperature") == 2.0, str(saved.get("temperature")))
        check("ai.save 模型写入",
              saved.get("chat_model") == "gpt-4o" and saved.get("image_model") == "dall-e-3",
              str(saved))
        check("ai.save base 原样保存", saved.get("base") == "https://api.lk888.ai/api/v1",
              str(saved.get("base")))

        r = be.call(92, "ai.save", {"key": "sk-test-12345"})
        check("ai.save 写 Key", (r or {}).get("result", {}).get("key_set") is True, str(r)[:200])
        r = be.call(93, "ai.get")
        check("ai.get 不回显 Key",
              "sk-test-12345" not in json.dumps((r or {}).get("result") or {}, ensure_ascii=False),
              str(r)[:200])
        r = be.call(94, "ai.save", {"key": ""})
        check("ai.save 空 Key 不清原有",
              (r or {}).get("result", {}).get("key_set") is True, str(r)[:200])

        r = be.call(95, "ai.chat", {"messages": []})
        check("ai.chat 空消息报错", r and r.get("error") is not None, str(r)[:200])
        r = be.call(96, "ai.chat", {"messages": [{"role": "user", "content": "hi"}]})
        check("ai.chat 缺模型报错", r and r.get("error") is not None, str(r)[:200])
        r = be.call(97, "ai.generate", {"kind": "image", "prompt": "x"})
        check("ai.generate 缺模型报错", r and r.get("error") is not None, str(r)[:200])
        r = be.call(98, "ai.feedback", {"question": ""})
        check("ai.feedback 空问题报错", r and r.get("error") is not None, str(r)[:200])

        # 没 Key 时起任务应回 job.failed，且带 config 分类
        r = be.call(99, "ai.chat", {"messages": [{"role": "user", "content": "hi"}],
                                    "model": "gpt-4o"})
        job = ((r or {}).get("result") or {}).get("job")
        check("ai.chat 起任务", bool(job), str(r)[:200])
        if job:
            kind, data = be.wait_job(timeout=30)
            check("无 Key 时 job.failed", kind == "job.failed", f"{kind} {str(data)[:160]}")
            check("job.failed 带消息", bool(data.get("message")), str(data)[:200])

        print("== 商品图（不联网部分）==")
        # 注意：shop.openOutput / shop.openDebug 会真的弹出资源管理器窗口，
        # 自动化测试里不调用；它们的路径推导已在 core_unit.py 里逐函数比对。
        r = be.call(100, "shop.get")
        sp = (r or {}).get("result") or {}
        check("shop.get", r and not err_of(r), err_of(r))
        check("shop.get 字段齐全",
              all(k in sp for k in ("username", "password_set", "keywords", "output_dir",
                                    "batch_size", "batch_gap", "click_image", "headless",
                                    "debug_dir")),
              str(list(sp.keys())))
        check("shop.get 默认值正确",
              sp.get("batch_size") == 3 and sp.get("batch_gap") == 3
              and sp.get("click_image") is True and sp.get("headless") is True
              and sp.get("password_set") is False,
              str({k: sp.get(k) for k in ("batch_size", "batch_gap", "click_image", "headless")}))
        check("shop.get 默认输出目录",
              str(sp.get("output_dir", "")).endswith("商战商品图"), str(sp.get("output_dir")))
        check("shop.get 带 debug_dir", bool(sp.get("debug_dir")), str(sp.get("debug_dir")))

        r = be.call(101, "shop.save", {"username": "  13800000000  ",
                                       "keywords": ["  aippt  ", "", "   ", "PPT模板"],
                                       "output_dir": "D:/out",
                                       "batch_size": 5, "batch_gap": 2,
                                       "click_image": False, "headless": False})
        check("shop.save", r and not err_of(r), err_of(r))
        s2 = (r or {}).get("result") or {}
        check("shop.save 用户名去空格", s2.get("username") == "13800000000", str(s2.get("username")))
        check("shop.save 关键词去空去空格",
              s2.get("keywords") == ["aippt", "PPT模板"], str(s2.get("keywords")))
        check("shop.save 输出目录原样保存", s2.get("output_dir") == "D:/out", str(s2.get("output_dir")))
        check("shop.save 数值/布尔写入",
              s2.get("batch_size") == 5 and s2.get("batch_gap") == 2
              and s2.get("click_image") is False and s2.get("headless") is False,
              str({k: s2.get(k) for k in ("batch_size", "batch_gap", "click_image", "headless")}))

        r = be.call(102, "shop.save", {"batch_size": "abc", "batch_gap": None})
        s3 = (r or {}).get("result") or {}
        check("shop.save 非法数值保持原值",
              s3.get("batch_size") == 5 and s3.get("batch_gap") == 2,
              f"{s3.get('batch_size')} / {s3.get('batch_gap')}")

        r = be.call(103, "shop.save", {"password": "pw-shop-test"})
        check("shop.save 写密码后 password_set",
              (r or {}).get("result", {}).get("password_set") is True, str(r)[:200])
        r = be.call(104, "shop.save", {"password": ""})
        check("shop.save 空密码不清原有",
              (r or {}).get("result", {}).get("password_set") is True, str(r)[:200])
        r = be.call(105, "shop.get")
        check("shop.get 不回显密码",
              "pw-shop-test" not in json.dumps((r or {}).get("result") or {}, ensure_ascii=False),
              str(r)[:200])
        # 落盘文件里也不能出现明文（DPAPI 加密）
        r = be.call(106, "sys.paths")
        cfg_path = Path(((r or {}).get("result") or {}).get("config") or "")
        if cfg_path.is_file():
            raw = cfg_path.read_text(encoding="utf-8")
            check("配置文件里密码是密文", "pw-shop-test" not in raw, raw[:120])
        else:
            check("配置文件里密码是密文", False, f"找不到配置文件 {cfg_path}")

        r = be.call(107, "shop.run", {})
        check("shop.run 有关键词时不因关键词报错",
              not err_of(r) or "输出文件夹" in err_of(r), err_of(r))
        r = be.call(108, "shop.save", {"keywords": []})
        check("shop.save 清空关键词", (r or {}).get("result", {}).get("keywords") == [], str(r)[:200])
        r = be.call(109, "shop.run", {})
        check("shop.run 无关键词报错",
              r and r.get("error") is not None and "关键词" in err_of(r), err_of(r))
        r = be.call(110, "shop.save", {"keywords": ["aippt"], "output_dir": ""})
        r = be.call(111, "shop.run", {})
        check("shop.run 无输出目录报错",
              r and r.get("error") is not None and "输出文件夹" in err_of(r), err_of(r))

        r = be.call(112, "shop.stop")
        check("shop.stop", r and (r.get("result") or {}).get("ok") is True, str(r)[:200])

        print("== 全能助手（不联网、不起浏览器）==")
        r = be.call(120, "toolbox.get")
        tb = (r or {}).get("result") or {}
        check("toolbox.get", r and not err_of(r), err_of(r))
        check("toolbox.get 字段齐全",
              all(k in tb for k in ("url", "delay", "page_size", "last_dir", "browser",
                                    "sheet", "xianyu_ready", "banfang_ready",
                                    "default_urls", "sites")),
              str(list(tb.keys())))
        check("toolbox.get 默认值正确",
              tb.get("url") == "https://www.588ku.com/" and tb.get("delay") == 800
              and tb.get("page_size") == 20 and tb.get("last_dir") == "",
              str({k: tb.get(k) for k in ("url", "delay", "page_size", "last_dir")}))
        check("toolbox.get 浏览器未打开",
              (tb.get("browser") or {}).get("open") is False, str(tb.get("browser")))
        check("toolbox.get 未导入表", tb.get("sheet") is None, str(tb.get("sheet")))
        check("toolbox.get 无扫描结果",
              tb.get("xianyu_ready") is False and tb.get("banfang_ready") is False,
              f"{tb.get('xianyu_ready')} / {tb.get('banfang_ready')}")
        check("toolbox.get 站点表齐全",
              set((tb.get("sites") or {}).keys()) ==
              {"qianku", "qiantu", "baotu", "xianyu", "banfang", "generic"},
              str(tb.get("sites")))
        check("toolbox.get 默认入口齐全",
              set((tb.get("default_urls") or {}).keys()) == {"redeem", "xianyu", "banfang"},
              str(tb.get("default_urls")))

        r = be.call(121, "toolbox.status")
        check("toolbox.status", r and not err_of(r), err_of(r))

        r = be.call(122, "toolbox.save", {"url": "  https://www.588ku.com/vip  ",
                                          "delay": 100, "page_size": 50,
                                          "last_dir": "D:/tmp"})
        check("toolbox.save", r and (r.get("result") or {}).get("ok") is True, str(r)[:200])
        r = be.call(123, "toolbox.get")
        tb2 = (r or {}).get("result") or {}
        check("toolbox.save url 去空格", tb2.get("url") == "https://www.588ku.com/vip", str(tb2.get("url")))
        check("toolbox.save delay 下限 300", tb2.get("delay") == 300, str(tb2.get("delay")))
        check("toolbox.save page_size 写入", tb2.get("page_size") == 50, str(tb2.get("page_size")))
        check("toolbox.save last_dir 写入", tb2.get("last_dir") == "D:/tmp", str(tb2.get("last_dir")))
        r = be.call(124, "toolbox.save", {"delay": 1500})
        check("toolbox.save 部分字段不影响其他",
              (r or {}).get("result", {}).get("ok") is True, str(r)[:200])
        r = be.call(125, "toolbox.get")
        tb3 = (r or {}).get("result") or {}
        check("toolbox.save delay 正常写入",
              tb3.get("delay") == 1500 and tb3.get("page_size") == 50, str(tb3))

        print("== 全能助手：兑换码表 ==")
        r = be.call(126, "toolbox.start", {})
        check("toolbox.start 未导入表报错",
              r and r.get("error") is not None and "兑换码表" in err_of(r), err_of(r))
        r = be.call(127, "toolbox.exportRedeem", {"path": "D:/x.xlsx"})
        check("toolbox.exportRedeem 无表报错",
              r and r.get("error") is not None and "没有可导出" in err_of(r), err_of(r))
        r = be.call(128, "toolbox.importTable", {})
        check("toolbox.importTable 缺 path 报错",
              r and r.get("error") is not None and "path" in err_of(r), err_of(r))
        r = be.call(129, "toolbox.xianyuExport", {"path": "D:/x.csv"})
        check("toolbox.xianyuExport 无数据报错",
              r and r.get("error") is not None and "还没有扫描结果" in err_of(r), err_of(r))
        r = be.call(130, "toolbox.banfangExport", {"path": "D:/x.xlsx"})
        check("toolbox.banfangExport 无数据报错",
              r and r.get("error") is not None and "还没有扫描结果" in err_of(r), err_of(r))

        tbdir = Path(tempfile.mkdtemp(prefix="dx_tb_"))
        try:
            import openpyxl
            src = tbdir / "兑换码.xlsx"
            wb = openpyxl.Workbook()
            ws = wb.active
            ws.append(["兑换码", "状态"])
            ws.append(["AAA-111", ""])
            ws.append(["BBB-222", ""])
            ws.append(["CCC-333", ""])
            wb.save(src)

            r = be.call(131, "toolbox.importTable", {"path": str(src)})
            imp = (r or {}).get("result") or {}
            check("toolbox.importTable", r and not err_of(r), err_of(r))
            check("toolbox.importTable 表头", imp.get("headers") == ["兑换码", "状态"], str(imp.get("headers")))
            check("toolbox.importTable 数据行",
                  imp.get("rows") == [["AAA-111", ""], ["BBB-222", ""], ["CCC-333", ""]]
                  and imp.get("total") == 3, str(imp)[:200])
            check("toolbox.importTable 列定位",
                  imp.get("code_col") == 0 and imp.get("status_col") == 1, str(imp)[:200])
            check("toolbox.importTable 文件名", imp.get("file") == "兑换码.xlsx", str(imp.get("file")))

            r = be.call(132, "toolbox.get")
            sh = ((r or {}).get("result") or {}).get("sheet") or {}
            check("toolbox.get 回读已导入表",
                  sh.get("rows") == 3 and sh.get("path") == str(src)
                  and sh.get("headers") == ["兑换码", "状态"], str(sh))
            check("toolbox.importTable 记下 last_dir",
                  ((r or {}).get("result") or {}).get("last_dir") == str(src.parent),
                  str(((r or {}).get("result") or {}).get("last_dir")))

            out = tbdir / "导出.xlsx"
            r = be.call(133, "toolbox.exportRedeem", {"path": str(out)})
            check("toolbox.exportRedeem", r and not err_of(r) and out.exists(), err_of(r))
            if out.exists():
                wb2 = openpyxl.load_workbook(out)
                ws2 = wb2.active
                grid = [["" if c.value is None else str(c.value) for c in row]
                        for row in ws2.iter_rows()]
                check("toolbox.exportRedeem 内容",
                      grid == [["兑换码", "状态"], ["AAA-111", ""], ["BBB-222", ""], ["CCC-333", ""]],
                      str(grid))
                check("toolbox.exportRedeem 表名", ws2.title == "兑换码", ws2.title)
                wb2.close()

            empty = tbdir / "只有表头.xlsx"
            wb3 = openpyxl.Workbook()
            wb3.active.append(["兑换码", "状态"])
            wb3.save(empty)
            r = be.call(134, "toolbox.importTable", {"path": str(empty)})
            check("toolbox.importTable 空表报错",
                  r and r.get("error") is not None and "没有数据行" in err_of(r), err_of(r))
        finally:
            shutil.rmtree(tbdir, ignore_errors=True)

        r = be.call(135, "toolbox.close")
        check("toolbox.close",
              r and (r.get("result") or {}).get("ok") is True
              and (r.get("result") or {}).get("browser", {}).get("open") is False, str(r)[:200])

        print("== 打卡域 ==")

        cur = ((be.call(139, "config.get") or {}).get("result") or {}).get("config") or {}
        r = be.call(140, "checkin.get")
        ck = (r or {}).get("result") or {}
        check("checkin.get", r and not err_of(r), err_of(r))
        s = ck.get("settings") or {}
        # 前面的 config.save 改过 hour/minute，这里只要求与当前配置一致
        check("checkin.get 设置读自配置",
              s.get("enabled") is True and s.get("hour") == cur.get("hour")
              and s.get("minute") == cur.get("minute")
              and s.get("headless") is True and s.get("max_captcha_retry") == 8
              and s.get("startup_checkin") is True, str(s))
        check("checkin.get 账号为空", ck.get("accounts") == [], str(ck.get("accounts")))
        check("checkin.get 计划任务摘要",
              isinstance(ck.get("schedule"), str) and ck["schedule"].startswith("计划任务"),
              str(ck.get("schedule")))
        check("checkin.get OCR 可用", ck.get("ocr_ok") is True, str(ck.get("ocr_ok")))
        check("checkin.get 状态为空", ck.get("state") == {}, str(ck.get("state")))
        check("checkin.get 数据目录在沙箱内",
              str(be.sandbox) in str(ck.get("data_dir", "")), str(ck.get("data_dir")))

        r = be.call(141, "checkin.remind")
        st = ((r or {}).get("result") or {}).get("state") or {}
        check("checkin.remind", r and not err_of(r), err_of(r))
        check("checkin.remind 写入日期",
              st.get("last_success_date") == time.strftime("%Y-%m-%d"), str(st))
        check("checkin.remind 写入时间",
              bool(re.fullmatch(r"\d{2}:\d{2}:\d{2}", str(st.get("last_success_time", "")))),
              str(st.get("last_success_time")))

        r = be.call(142, "checkin.get")
        check("checkin.get 回读打卡状态",
              ((r or {}).get("result") or {}).get("state", {}).get("last_success_date")
              == time.strftime("%Y-%m-%d"), str((r or {}).get("result", {}).get("state")))

        print("== 打卡设置保存 ==")

        r = be.call(143, "checkin.save", {
            "settings": {"enabled": True, "hour": 25, "minute": 99, "headless": True,
                         "max_captcha_retry": 99, "startup_checkin": False},
            "accounts": [
                {"label": "测试A", "username": "userA", "enabled": True, "password": "secret-A"},
                {"label": "测试B", "username": "userB", "enabled": False, "password": ""},
            ],
        })
        saved = (r or {}).get("result") or {}
        check("checkin.save", r and not err_of(r), err_of(r))
        check("checkin.save 数值钳制",
              saved.get("settings", {}).get("hour") == 23
              and saved.get("settings", {}).get("minute") == 59
              and saved.get("settings", {}).get("max_captcha_retry") == 30,
              str(saved.get("settings")))
        check("checkin.save 密文不回传",
              all("password" not in a for a in saved.get("accounts", [])),
              str(saved.get("accounts")))
        check("checkin.save password_set 标记",
              [a.get("password_set") for a in saved.get("accounts", [])] == [True, False],
              str(saved.get("accounts")))
        check("checkin.save 测试模式提示",
              "测试模式" in str(saved.get("message", "")), str(saved.get("message")))

        cfg_now = ((be.call(144, "config.get") or {}).get("result") or {}).get("config") or {}
        accs = cfg_now.get("accounts") or []
        check("checkin.save 密码已加密落盘",
              len(accs) == 2 and accs[0].get("password") not in ("", "secret-A"),
              str([{k: v for k, v in a.items() if k != "password"} for a in accs]))
        old_pw = accs[0].get("password") if accs else None

        r = be.call(145, "checkin.save", {"accounts": [
            {"label": "测试A", "username": "userA", "enabled": True, "password": ""},
        ]})
        cfg_now2 = ((be.call(146, "config.get") or {}).get("result") or {}).get("config") or {}
        accs2 = cfg_now2.get("accounts") or []
        check("checkin.save 空密码沿用旧密文",
              r and not err_of(r) and len(accs2) == 1 and accs2[0].get("password") == old_pw,
              err_of(r) or str([{k: v for k, v in a.items() if k != "password"} for a in accs2]))

        be.call(147, "checkin.save", {"accounts": [
            {"label": "测试A", "username": "userA", "enabled": False, "password": ""},
        ]})
        r = be.call(148, "checkin.run", {"headless": True})
        check("checkin.run 无启用账号报错",
              r and r.get("error") and "没有启用的账号" in err_of(r), err_of(r))

        print("== 关闭 ==")


        r = be.call(50, "sys.shutdown")
        check("sys.shutdown", r and (r.get("result") or {}).get("ok") is True, str(r)[:200])
        try:
            code = be.proc.wait(10)
            check("收到 shutdown 后进程退出", True, f"exit={code}")
        except Exception as e:
            check("收到 shutdown 后进程退出", False, str(e))

        failed = [x for x in results if not x[1]]
        print(f"\n{len(results) - len(failed)}/{len(results)} 通过")
        for name, _, detail in failed:
            print(f"  失败：{name}  {detail}")
        return 0 if not failed else 1
    finally:
        be.close()


if __name__ == "__main__":
    sys.exit(main())
