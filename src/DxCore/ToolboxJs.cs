namespace DxCore;

/// <summary>
/// 注入页面的 JS（由原来 Chrome 插件的 content.js 移植）。
/// 与 Python 侧 toolbox_js.JS 逐字一致，用原始字符串字面量原样搬运，不做任何转义。
/// 对外只暴露 window.__U：site / siteName / query / test / xianyu.scan / bf.start|snapshot|stop
/// </summary>
public static class ToolboxJs
{
    public const string Js =
"""
(() => {
  if (window.__U && window.__U.__v === 3) return;

  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

  const SITE_NAMES = {
    qianku: '千库网', qiantu: '千图网', baotu: '包图网',
    xianyu: '闲鱼', banfang: '半方数卡', generic: '通用站点'
  };

  function site() {
    const h = (location.hostname || '').toLowerCase();
    if (h.includes('588ku.com')) return 'qianku';
    if (h.includes('58pic.com') || h.includes('chaopx.com') || h.includes('chaotucdn.com')) return 'qiantu';
    if (h.includes('ibaotu.com')) return 'baotu';
    if (h.includes('2.taobao.com') || h.includes('taobao.com')) return 'xianyu';
    if (h.includes('bfsup.com')) return 'banfang';
    return 'generic';
  }

  // ================= 闲鱼订单 =================
  function scrapeOrders() {
    const rows = [];
    const allRows = document.querySelectorAll('tr');
    const headerRows = Array.from(allRows).filter((row) => (row.textContent || '').includes('订单号'));
    headerRows.forEach((headerRow) => {
      try {
        const headerText = headerRow.textContent || '';
        const orderIdMatch = headerText.match(/订单号\s*[:：]\s*(\d+)/);
        const createTimeMatch = headerText.match(/创建时间\s*[:：]\s*(\d{4}-\d{2}-\d{2}\s\d{2}:\d{2}:\d{2})/);
        if (!orderIdMatch) return;
        const orderId = orderIdMatch[1].trim();
        const createTime = createTimeMatch ? createTimeMatch[1].trim() : '';
        const dataRow = headerRow.nextElementSibling;
        if (!dataRow) return;
        const cells = dataRow.querySelectorAll('td');
        if (cells.length < 5) return;

        const productCell = cells[0];
        let name = '';
        const cellText = productCell.innerText || productCell.textContent || '';
        for (const line of cellText.split('\n')) {
          const t = line.trim();
          if (t) { name = t; break; }
        }
        let spec = '';
        const specEl = Array.from(productCell.querySelectorAll('*'))
          .find((el) => (el.textContent || '').trim().startsWith('规格名称'));
        if (specEl) spec = specEl.textContent.replace(/规格名称\s*[:：]/, '').trim();

        const price = (cells[1]?.textContent || '').trim();
        const quantity = (cells[2]?.textContent || '').trim();
        const afterSale = (cells[3]?.textContent || '').trim() || '无';
        const statusText = cells[4]?.innerText || cells[4]?.textContent || '';
        const status = statusText.split('\n')[0].trim();
        const paymentText = cells[5]?.innerText || cells[5]?.textContent || '';
        const payment = paymentText.split('\n')[0].trim();

        rows.push([orderId, createTime, name, spec, price, quantity, afterSale, status, payment]);
      } catch (e) { /* 单行解析失败不影响其余 */ }
    });
    return rows;
  }

  function findNextPageButton() {
    const disabled = (el) => el.closest('.ant-pagination-disabled, .disabled, .uni-pagination--disabled') ||
      el.disabled || el.getAttribute('aria-disabled') === 'true';
    let btn = document.querySelector('.ant-pagination-next:not(.ant-pagination-disabled) a, .ant-pagination-next:not(.ant-pagination-disabled) button');
    if (btn && !disabled(btn)) return btn;
    btn = document.querySelector('.el-pagination .btn-next:not(.disabled)');
    if (btn && !disabled(btn)) return btn;
    const cands = document.querySelectorAll('.uni-pagination__btn, [class*="pagination"] [class*="next"], .ant-pagination-item-link');
    for (const el of cands) {
      const t = (el.textContent || '').trim();
      if ((t === '>' || t === '›' || t === '下一页' || t === 'next') && !disabled(el)) return el;
    }
    const pagination = document.querySelector('[class*="pagination"], [class*="Pagination"]');
    if (pagination) {
      const links = pagination.querySelectorAll('a, button, span[role="button"], [role="button"]');
      for (const el of links) {
        const t = (el.textContent || '').trim();
        if ((t === '>' || t === '›' || t === '下一页') && !disabled(el)) return el;
      }
    }
    return null;
  }

  function getFirstOrderIdOnPage() {
    for (const row of document.querySelectorAll('tr')) {
      const m = (row.textContent || '').match(/订单号\s*[:：]\s*(\d+)/);
      if (m) return m[1];
    }
    return null;
  }

  function waitForPageLoad(prevOrderId) {
    return new Promise((resolve) => {
      const start = Date.now();
      const check = () => {
        if (Date.now() - start > 5000) return resolve();
        const cur = getFirstOrderIdOnPage();
        if (cur && cur !== prevOrderId) return resolve();
        setTimeout(check, 300);
      };
      setTimeout(check, 800);
    });
  }

  async function scanXianyu() {
    const headers = ['订单编号', '创建时间', '宝贝的名称', '宝贝的规格', '宝贝的单价', '购买数量', '售后状态', '订单状态', '实收款'];
    const all = [];
    const seen = new Set();
    for (let page = 1; page <= 100; page++) {
      const rows = scrapeOrders();
      if (!rows.length) break;
      let fresh = 0;
      for (const r of rows) {
        const key = r.slice(0, 3).join('|');
        if (seen.has(key)) continue;
        seen.add(key);
        all.push(r);
        fresh++;
      }
      const prevId = getFirstOrderIdOnPage();
      const nextBtn = findNextPageButton();
      if (!nextBtn || fresh === 0) break;
      nextBtn.click();
      await waitForPageLoad(prevId);
      await sleep(500);
    }
    return { headers, rows: all };
  }

  // ================= 半方数卡 =================
  let bfStopFlag = false;
  const bfState = { running: false, done: false, error: '', pages: 0, count: 0, data: null };

  function bfExtractStructuredText(td) {
    const blocks = [];
    const walk = (el) => {
      if (el.nodeType === 1) {
        const style = window.getComputedStyle ? window.getComputedStyle(el) : null;
        if (style && (style.display === 'none' || style.visibility === 'hidden')) return;
      }
      if (el.nodeType === 3) {
        const t = (el.nodeValue || '').trim();
        if (t) blocks.push(t);
        return;
      }
      if (el.nodeType !== 1) return;
      if (el.tagName === 'BR') { blocks.push('\n'); return; }
      let hasBlockChild = false;
      for (const child of el.childNodes) {
        if (child.nodeType === 1 && child.tagName !== 'BR') {
          const cn = (child.textContent || '').trim();
          if (cn) { hasBlockChild = true; break; }
        }
      }
      if (hasBlockChild) {
        for (const child of el.childNodes) walk(child);
        blocks.push('\n');
      } else {
        const t = (el.textContent || '').trim().replace(/\s+/g, ' ');
        if (t) blocks.push(t);
      }
    };
    walk(td);
    return blocks.join('').replace(/\n+/g, '\n').replace(/^\n+|\n+$/g, '').trim();
  }

  function bfGetMainTbody() {
    const all = Array.from(document.querySelectorAll('.ant-table-tbody'));
    for (const tb of all) {
      const txt = tb.textContent || '';
      if (/半方单号|CG\d{18}/.test(txt)) return tb;
    }
    return null;
  }

  function bfGetHeaders() {
    const tb = bfGetMainTbody();
    if (!tb) return [];
    const tableRoot = tb.closest('.ant-table');
    if (!tableRoot) return [];
    const headers = [];
    tableRoot.querySelectorAll('.ant-table-thead th').forEach((th) => {
      headers.push((th.textContent || '').trim().replace(/\s+/g, ' '));
    });
    return headers;
  }

  function bfParseOrderMeta(text) {
    const out = {};
    const labels = ['半方单号', '货源单号', '创建时间', '结算模式', '订单号', '单号'];
    for (const lab of labels) {
      const re = new RegExp(lab + '[：:]\\s*([^\\s半方货源创建结算订单]+.*?)(?=\\s*(半方单号|货源单号|创建时间|结算模式|订单号|单号|$))', 's');
      const m = text.match(re);
      if (m) out[lab] = m[1].trim();
    }
    return out;
  }

  function bfParseTable() {
    const tbody = bfGetMainTbody();
    const baseHeaders = bfGetHeaders();
    const extraHeaders = ['半方单号', '货源单号', '创建时间', '结算模式'];
    const headers = [...baseHeaders, ...extraHeaders];
    if (baseHeaders.length === 0) {
      document.querySelectorAll('table thead th').forEach((th) => {
        headers.push((th.textContent || '').trim().replace(/\s+/g, ' '));
      });
    }

    const rows = [];
    if (!tbody) return { headers, rows };

    const directTrs = Array.from(tbody.children).filter((el) => el.tagName === 'TR');
    let currentRow = null;
    const flush = () => { if (currentRow) { rows.push(currentRow); currentRow = null; } };

    directTrs.forEach((tr) => {
      if (tr.classList.contains('ant-table-expanded-row')) return;
      if (tr.classList.contains('ant-table-measure-row')) return;
      const cells = tr.querySelectorAll(':scope > td');
      if (cells.length === 0) return;

      const trText = (tr.innerText || tr.textContent || '').trim();
      const startsNewOrder = /半方单号|^\s*CG\d{18}/.test(trText);
      const isProductRow = /卡券|直充|供应编号|商品编号|面值/.test(trText);

      if (startsNewOrder) {
        flush();
        currentRow = baseHeaders.map((_, ci) => {
          const td = cells[ci];
          if (!td) return '';
          const name = baseHeaders[ci] || '';
          if (name.includes('商品信息') || name.includes('充值账号') || name.includes('卡券信息')) return '';
          return (td.innerText || td.textContent || '').trim().replace(/\s+/g, ' ');
        });
        extraHeaders.forEach(() => currentRow.push(''));
        // 只解析第一格：整行文本会把后面几列的金额/账号也吞进「结算模式」
        const descCell = cells[0];
        const descText = descCell ? (descCell.innerText || descCell.textContent || '') : trText;
        const meta = bfParseOrderMeta(descText);
        currentRow[baseHeaders.length + 0] = meta['半方单号'] || '';
        currentRow[baseHeaders.length + 1] = meta['货源单号'] || '';
        currentRow[baseHeaders.length + 2] = meta['创建时间'] || '';
        currentRow[baseHeaders.length + 3] = meta['结算模式'] || '';
      } else if (isProductRow) {
        if (!currentRow) {
          currentRow = baseHeaders.map(() => '');
          extraHeaders.forEach(() => currentRow.push(''));
        }
        cells.forEach((td, ci) => {
          const name = baseHeaders[ci] || '';
          let txt;
          if (name.includes('商品信息') || name.includes('充值账号') || name.includes('卡券信息')) {
            txt = bfExtractStructuredText(td);
          } else {
            txt = (td.innerText || td.textContent || '').trim().replace(/\s+/g, ' ');
          }
          if (txt) currentRow[ci] = currentRow[ci] ? currentRow[ci] + '\n' + txt : txt;
        });
      }
    });
    flush();
    return { headers, rows };
  }

  function bfFindNextPageBtn() {
    let btn = document.querySelector('.ant-pagination-next:not(.ant-pagination-disabled):not([aria-disabled="true"])');
    if (btn) return btn;
    btn = document.querySelector('.ant-pagination-item-link[aria-label="next"]:not([aria-disabled="true"])');
    if (btn) return btn;
    const paginations = document.querySelectorAll('[class*="pagination"], [class*="Pagination"]');
    for (const p of paginations) {
      for (const el of p.querySelectorAll('a, button, li')) {
        const t = (el.textContent || '').trim();
        const label = el.getAttribute('aria-label') || '';
        if ((t === '>' || t === '›' || label.includes('next') || label.includes('Next')) &&
            !el.classList.contains('ant-pagination-disabled') &&
            el.getAttribute('aria-disabled') !== 'true') return el;
      }
    }
    return null;
  }

  function bfGetTotalPages() {
    const p = document.querySelector('.ant-pagination, [class*="pagination"]');
    if (p) {
      const text = p.textContent || '';
      const m = text.match(/共\s*(\d+)\s*页/);
      if (m) return parseInt(m[1], 10);
      const t = text.match(/共\s*(\d+)\s*条/);
      if (t) return Math.ceil(parseInt(t[1], 10) / 20);
    }
    return 0;
  }

  function bfWaitForUpdate(prevFp) {
    return new Promise((resolve) => {
      const start = Date.now();
      const check = () => {
        if (Date.now() - start > 12000) return resolve();
        const { rows } = bfParseTable();
        if (rows.length > 0) {
          const cur = rows[0].join('|');
          if (cur && cur !== prevFp) return resolve();
        }
        setTimeout(check, 300);
      };
      setTimeout(check, 500);
    });
  }

  async function bfTrySetPageSize(n) {
    try {
      const box = document.querySelector('.ant-pagination-options .ant-select');
      if (!box) return false;
      const cur = (box.textContent || '').trim();
      if (cur === String(n)) return true;
      const selector = box.querySelector('.ant-select-selector') || box;
      selector.dispatchEvent(new MouseEvent('mousedown', { bubbles: true }));
      await sleep(350);
      const opts = document.querySelectorAll('.ant-select-dropdown:not(.ant-select-dropdown-hidden) .ant-select-item-option');
      for (const o of opts) {
        if ((o.textContent || '').trim() === String(n)) {
          o.dispatchEvent(new MouseEvent('click', { bubbles: true }));
          await sleep(600);
          return true;
        }
      }
      document.body.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    } catch (e) { /* 设置失败就按默认条数扫描 */ }
    return false;
  }

  async function bfScanAllPages(pageSize) {
    bfStopFlag = false;
    bfState.pages = 0;
    bfState.count = 0;

    if (pageSize) await bfTrySetPageSize(pageSize);
    await sleep(400);

    const allRows = [];
    let headers = [];
    let maxPages = bfGetTotalPages() || 9999;
    const seen = new Set();
    let prevFp = '';

    for (let pageNum = 1; ; pageNum++) {
      if (bfStopFlag) break;

      const { headers: h, rows } = bfParseTable();
      if (h.length > 0 && headers.length === 0) headers = h;

      const fp = rows.length ? rows[0].join('|') : '';
      if (fp && fp === prevFp && pageNum > 1) break;
      if (rows.length === 0 && pageNum > 1) break;

      seen.add(fp);
      rows.forEach((r) => allRows.push(r));
      prevFp = fp;

      bfState.pages = pageNum;
      bfState.count = allRows.length;

      const nextBtn = bfFindNextPageBtn();
      if (!nextBtn || pageNum >= maxPages) break;
      nextBtn.click();
      await bfWaitForUpdate(fp);
      await sleep(400);
    }

    return { headers, rows: allRows };
  }

  // ================= 兑换码查询 =================
  function setInputValue(input, value) {
    try {
      const setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value').set;
      setter.call(input, value);
    } catch (e) { input.value = value; }
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
  }

  function getSearchInputQianku() {
    let el = document.querySelector('input[placeholder*="券码"],input[placeholder*="兑换码"]');
    if (el) return el;
    const cands = Array.from(document.querySelectorAll('label,span,div,th,td'))
      .filter((n) => /兑换码/.test((n.textContent || '').trim()));
    for (const node of cands) {
      el = node.querySelector('input') || (node.closest('tr') && node.closest('tr').querySelector('input'));
      if (el && el.offsetWidth > 0) return el;
    }
    return document.querySelector('input[type="text"]');
  }

  function getSearchButtonQianku(input) {
    const byText = (root, text) => {
      for (const sel of ['button', 'input[type="button"]', 'input[type="submit"]', 'a', 'span']) {
        for (const n of Array.from((root || document).querySelectorAll(sel))) {
          if ((n.value || n.textContent || '').trim() === text) return n;
        }
      }
      return null;
    };
    let p = input;
    for (let i = 0; i < 5 && p; i++) {
      const btn = byText(p, '查询');
      if (btn) return btn;
      p = p.parentElement;
    }
    return byText(document, '查询');
  }

  function parseResultQianku() {
    for (const tb of document.querySelectorAll('table')) {
      const headerCells = Array.from(tb.querySelectorAll('thead th, tr th'));
      const statusIdx = headerCells.findIndex((th) => (th.textContent || '').includes('使用状态'));
      if (statusIdx === -1) continue;
      const row = tb.querySelector('tbody tr') || tb.querySelector('tr:nth-child(2)');
      if (!row) continue;
      const cells = row.querySelectorAll('td');
      const text = ((cells[statusIdx] && cells[statusIdx].textContent) || row.textContent || '').trim();
      if (text.includes('未使用') || text.includes('未兑换')) return '未使用';
      if (text.includes('已使用') || text.includes('已兑换')) return '已兑换';
      if (text.includes('无效') || text.includes('不存在')) return '已作废';
    }
    for (const td of document.querySelectorAll('td')) {
      const t = (td.textContent || '').trim();
      if (t.includes('未使用') || t.includes('未兑换')) return '未使用';
      if (t.includes('已使用') || t.includes('已兑换')) return '已兑换';
      if (t.includes('无效') || t.includes('不存在')) return '已作废';
    }
    return null;
  }

  let lastAlertFlag = null;

  function setupAlertInterception() {
    if (window.__UAlertHooked) return;
    window.__UAlertHooked = true;
    try {
      const raw = window.alert;
      window.alert = function (msg) {
        const t = String(msg || '').toLowerCase();
        if (t.includes('无数据') || t.includes('不存在') || t.includes('无效')) lastAlertFlag = '已作废';
        return true;
      };
    } catch (e) { /* 页面 CSP 拦截时忽略 */ }
  }

  async function queryQianku(code) {
    const input = getSearchInputQianku();
    const btn = getSearchButtonQianku(input);
    if (!input || !btn) throw new Error('找不到输入框或查询按钮');
    lastAlertFlag = null;
    setupAlertInterception();
    setInputValue(input, '');
    setInputValue(input, code);
    btn.click();
    const start = Date.now();
    while (Date.now() - start < 8000) {
      if (lastAlertFlag) return lastAlertFlag;
      if (/无数据|不存在|错误/i.test(document.body.innerText || '')) return '已作废';
      const r = parseResultQianku();
      if (r) return r;
      await sleep(200);
    }
    throw new Error('超时');
  }

  async function waitForStatusBaotu(maxSeconds) {
    const start = Date.now();
    while (Date.now() - start < maxSeconds * 1000) {
      for (const row of document.querySelectorAll('table tr')) {
        const cells = row.querySelectorAll('td');
        if (cells.length >= 6) {
          const status = (cells[5].textContent || '').trim();
          if (status === '已使用' || status === '未使用') return status;
        }
      }
      await sleep(1000);
    }
    return '未找到';
  }

  async function queryBaotu(cardNumber) {
    if (document.readyState !== 'complete') {
      await new Promise((resolve) => window.addEventListener('load', resolve, { once: true }));
    }
    const inputElement = document.querySelector('input[type="text"]');
    const searchButton = document.querySelector('input[value="搜索"]');
    if (!inputElement || !searchButton) throw new Error('找不到输入框或搜索按钮');
    inputElement.value = '';
    await sleep(500);
    inputElement.value = cardNumber;
    inputElement.dispatchEvent(new Event('input', { bubbles: true }));
    inputElement.dispatchEvent(new Event('change', { bubbles: true }));
    await sleep(500);
    searchButton.click();
    return await waitForStatusBaotu(15);
  }

  function getQiantuButton() {
    const hasQuery = (el) => ((el.value || el.textContent || '').trim()).includes('查询');
    const section = Array.from(document.querySelectorAll('div,section,form')).find((el) =>
      (el.textContent || '').includes('兑换码使用情况') && el.offsetParent);
    if (section) {
      for (const sel of ['button', 'input[type="button"]', 'input[type="submit"]', 'a.btn', 'a', 'span', 'div']) {
        for (const n of section.querySelectorAll(sel)) {
          if (hasQuery(n) && n.offsetParent && !n.disabled) return n;
        }
      }
    }
    for (const sel of ['button', 'input[type="button"]', 'input[type="submit"]', 'a', 'span', 'div[role="button"]']) {
      for (const n of document.querySelectorAll(sel)) {
        if (hasQuery(n) && n.offsetParent && !n.disabled) return n;
      }
    }
    return null;
  }

  function getQiantuInput() {
    const section = Array.from(document.querySelectorAll('div,section,form')).find((el) =>
      (el.textContent || '').includes('兑换码使用情况') && el.offsetParent);
    if (section) {
      const inp = section.querySelector('input[type="text"]');
      if (inp && inp.offsetParent) return inp;
    }
    let el = document.querySelector('input[placeholder*="兑换码"],input[placeholder*="请输入"]');
    if (el && el.offsetParent) return el;
    const btn = getQiantuButton();
    if (btn) {
      const form = btn.closest('form,div,table');
      if (form) {
        el = form.querySelector('input[type="text"]');
        if (el && el.offsetParent) return el;
      }
    }
    return document.querySelector('input[type="text"]');
  }

  function parseResultQiantu() {
    for (const tb of document.querySelectorAll('table')) {
      const rows = tb.querySelectorAll('tr');
      const headerRow = rows[0];
      if (!headerRow) continue;
      const headers = Array.from(headerRow.querySelectorAll('th, td')).map((c) => (c.textContent || '').trim());
      const statusIdx = headers.findIndex((h) => h.includes('使用状态'));
      if (statusIdx === -1) continue;
      for (let i = 1; i < rows.length; i++) {
        const cells = rows[i].querySelectorAll('td');
        const text = ((cells[statusIdx] && cells[statusIdx].textContent) || '').trim();
        if (text.includes('未使用') || text.includes('未兑换')) return '未使用';
        if (text.includes('已使用') || text.includes('已兑换')) return '已兑换';
      }
    }
    for (const td of document.querySelectorAll('td')) {
      const t = (td.textContent || '').trim();
      if (t === '未使用' || t === '已使用') return t;
    }
    return null;
  }

  async function queryQiantu(code) {
    const input = getQiantuInput();
    const btn = getQiantuButton();
    if (!input || !btn) throw new Error('找不到兑换码输入框或查询按钮');
    setInputValue(input, '');
    await sleep(300);
    setInputValue(input, code);
    await sleep(300);
    btn.click();
    await sleep(1200);
    const start = Date.now();
    while (Date.now() - start < 15000) {
      const r = parseResultQiantu();
      if (r) return r;
      await sleep(500);
    }
    return '未找到';
  }

  function findInputGeneric() {
    for (const ta of document.querySelectorAll('textarea')) {
      if (ta.offsetParent && !ta.disabled) return ta;
    }
    for (const inp of document.querySelectorAll('input[type="text"]')) {
      if (inp.offsetParent && !inp.disabled) return inp;
    }
    return document.querySelector('input[type="text"], textarea');
  }

  function findButtonGeneric() {
    const all = document.querySelectorAll('button, uni-button, input[type="button"], input[type="submit"], a, span, div[role="button"]');
    for (const el of all) {
      const t = (el.value || el.textContent || '').trim();
      if (t.includes('查询') || t.includes('搜索') || t.includes('提交')) return el;
    }
    return null;
  }

  function parseResultGeneric() {
    for (const tb of document.querySelectorAll('table, .uni-table')) {
      const rows = tb.querySelectorAll('tr');
      for (let i = 1; i < rows.length; i++) {
        for (const c of rows[i].querySelectorAll('td')) {
          const t = (c.textContent || '').trim();
          if (t.includes('未使用') || t.includes('未兑换')) return '未使用';
          if (t.includes('已使用') || t.includes('已兑换')) return '已兑换';
          if (t.includes('无效') || t.includes('不存在')) return '已作废';
        }
      }
    }
    return null;
  }

  async function queryGeneric(code) {
    const input = findInputGeneric();
    const btn = findButtonGeneric();
    if (!input || !btn) throw new Error('找不到输入框或查询按钮');
    setInputValue(input, '');
    await sleep(200);
    setInputValue(input, code);
    await sleep(300);
    btn.click();
    await sleep(1000);
    const start = Date.now();
    while (Date.now() - start < 10000) {
      const r = parseResultGeneric();
      if (r) return r;
      await sleep(500);
    }
    return '查询超时';
  }

  async function queryOne(code) {
    const s = site();
    if (s === 'qianku') return queryQianku(code);
    if (s === 'baotu') return queryBaotu(code);
    if (s === 'qiantu') return queryQiantu(code);
    if (s === 'xianyu' || s === 'banfang') throw new Error('当前页面不支持兑换码查询，请切到兑换码查询页');
    return queryGeneric(code);
  }

  function testElements() {
    const s = site();
    let input = null, btn = null;
    if (s === 'qianku') { input = getSearchInputQianku(); btn = getSearchButtonQianku(input); }
    else if (s === 'baotu') {
      input = document.querySelector('input[type="text"]');
      btn = document.querySelector('input[value="搜索"]');
    } else if (s === 'qiantu') { input = getQiantuInput(); btn = getQiantuButton(); }
    else { input = findInputGeneric(); btn = findButtonGeneric(); }
    return {
      site: s, siteName: SITE_NAMES[s] || '通用站点',
      input: !!input, button: !!btn,
      url: location.href
    };
  }

  window.__U = {
    __v: 3,
    site,
    siteName: () => SITE_NAMES[site()] || '通用站点',
    query: queryOne,
    test: testElements,
    xianyu: { scan: scanXianyu },
    bf: {
      start(pageSize) {
        if (bfState.running) return { ok: false, msg: '正在扫描中' };
        bfState.running = true;
        bfState.done = false;
        bfState.error = '';
        bfState.pages = 0;
        bfState.count = 0;
        bfState.data = null;
        bfStopFlag = false;
        bfScanAllPages(pageSize).then((d) => {
          bfState.data = d;
          bfState.count = d.rows.length;
          bfState.running = false;
          bfState.done = true;
        }).catch((e) => {
          bfState.error = String((e && e.message) || e);
          bfState.running = false;
          bfState.done = true;
        });
        return { ok: true };
      },
      stop() { bfStopFlag = true; return { ok: true }; },
      snapshot() {
        return {
          running: bfState.running, done: bfState.done, error: bfState.error,
          pages: bfState.pages, count: bfState.count, data: bfState.data
        };
      }
    }
  };
})();
""";
}
