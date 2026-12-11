(() => {
  'use strict';
  const repo = 'wujianqin0000/inkstone-markdown';
  const releasePage = `https://github.com/${repo}/releases/latest`;
  const verifiedVersion = document.querySelectorAll('[data-release-version]')[0].textContent.trim();
  const formatSize = bytes => bytes < 1048576 ? `${(bytes / 1024).toFixed(0)} KiB` : `${(bytes / 1048576).toFixed(1)} MiB`;
  const demo = document.querySelector('.app-window');
  document.querySelectorAll('[data-mode]').forEach(button => button.addEventListener('click', () => {
    const edit = button.dataset.mode === 'edit';
    demo.dataset.demoMode = edit ? 'edit' : 'read';
    document.querySelector('.demo-source').hidden = !edit;
    document.querySelector('[data-mode-label]').textContent = edit ? '编辑模式 · 实时预览' : '阅读模式';
    document.querySelectorAll('[data-mode]').forEach(item => item.setAttribute('aria-pressed', String(item === button)));
  }));

  const formats = {
    html: {title:'单个文件，轻松分享', description:'样式、已获取的图片、数学公式字体与流程图嵌入一个 HTML 文件。离开源文件夹，也能在浏览器中离线阅读。', note:'适合分享笔记、归档网页和跨设备阅读。', type:'HTML', paper:'让文字，\n自由抵达。', bottom:'一个文件，完整表达。'},
    pdf: {title:'固定版式的 PDF', description:'导出时选择 A4 纵向或横向，保留正文、公式、图片与图表。让文档以稳定的版式，抵达每一位读者。', note:'适合打印、正式交付与长期归档。', type:'PDF', paper:'把此刻，\n好好留存。', bottom:'固定版式，从容分享。'},
    word: {title:'方便继续编辑的 Word', description:'正文、标题、表格和支持的数学公式保留为可编辑内容。流程图以图片保留，方便排版与分享。', note:'不需要预先安装 Microsoft Word 即可导出。', type:'DOCX', paper:'让想法，\n继续生长。', bottom:'可编辑，才有更多可能。'}
  };
  const tabs = [...document.querySelectorAll('[data-format]')];
  function selectFormat(button, focus = false) {
    const value = formats[button.dataset.format];
    tabs.forEach(tab => { tab.setAttribute('aria-selected', String(tab === button)); tab.tabIndex = tab === button ? 0 : -1; });
    document.querySelector('#format-panel').setAttribute('aria-labelledby', button.id);
    document.querySelector('[data-format-title]').textContent = value.title;
    document.querySelector('[data-format-description]').textContent = value.description;
    document.querySelector('[data-format-note]').textContent = value.note;
    document.querySelector('[data-paper-type]').textContent = value.type;
    document.querySelector('[data-paper-title]').textContent = value.paper;
    document.querySelector('[data-paper-bottom]').textContent = value.bottom;
    if (focus) button.focus();
  }
  tabs.forEach((button, index) => {
    button.addEventListener('click', () => selectFormat(button));
    button.addEventListener('keydown', event => {
      let next;
      if (event.key === 'ArrowRight') next = (index + 1) % tabs.length;
      if (event.key === 'ArrowLeft') next = (index + tabs.length - 1) % tabs.length;
      if (event.key === 'Home') next = 0;
      if (event.key === 'End') next = tabs.length - 1;
      if (next === undefined) return;
      event.preventDefault(); selectFormat(tabs[next], true);
    });
  });

  // The stable release-page link remains usable without JS, on timeout or rate limiting.
  async function loadRelease() {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), 7000);
    try {
      const response = await fetch(`https://api.github.com/repos/${repo}/releases/latest`, {signal:controller.signal, headers:{Accept:'application/vnd.github+json'}});
      if (!response.ok) throw new Error('Release information unavailable');
      const release = await response.json();
      const tag = /^v?\d+\.\d+\.\d+$/.test(release.tag_name) ? release.tag_name : null;
      const assets = Array.isArray(release.assets) ? release.assets : [];
      const installer = tag && assets.find(asset => asset.name === `Inkstone-${tag.replace(/^v/, '')}-Setup-x64.exe`);
      const url = installer && new URL(installer.browser_download_url);
      const expectedPath = tag && `/` + repo + `/releases/download/${tag}/`;
      if (release.draft || release.prerelease || !tag || !url || url.origin !== 'https://github.com' || !url.pathname.startsWith(expectedPath) || url.search || url.hash || url.username || url.password || !Number.isSafeInteger(installer.size) || installer.size <= 0) throw new Error('Unexpected release information');
      document.querySelectorAll('[data-download]').forEach(link => {link.href = url.href; link.setAttribute('aria-label', `下载墨阅 ${tag} Windows x64 安装包`);});
      document.querySelectorAll('[data-release-version]').forEach(item => item.textContent = tag.startsWith('v') ? tag : 'v' + tag);
      const core = assets.find(asset => asset.name === `Inkstone-Core-${tag.replace(/^v/, '')}-x64.zip`);
      const online = Boolean(core);
      document.querySelectorAll('[data-release-size]').forEach(item => {
        item.textContent = `安装包：${formatSize(installer.size)} · ${online ? '在线安装器' : '完整离线包'}`;
        item.title = `${tag} · ${installer.size.toLocaleString('zh-CN')} 字节`;
      });
      document.querySelectorAll('[data-package-note]').forEach(item => item.textContent = online
        ? `安装时另下载${Number.isSafeInteger(core.size) && core.size > 0 ? '约 ' + formatSize(core.size) + ' ' : ''}核心程序，缺少的组件按需获取。`
        : '完整包已包含离线运行组件，安装时无需下载缺少的依赖。');
      document.querySelectorAll('[data-install-kind]').forEach(item => item.textContent = online ? '组件按需下载' : '完整离线安装');
      document.querySelectorAll('[data-install-description]').forEach(item => item.textContent = online ? '在线安装器下载核心程序，缺少的阅读运行环境在首次启动时准备，Word 组件在首次导出 Word 时下载。已有组件会复用，后续可离线使用。' : '安装包包含完整离线运行组件。已经安装墨阅？在软件中检查更新，常规升级只下载变化的文件。');
      document.querySelectorAll('[data-install-faq]').forEach(item => item.textContent = online ? '支持 Windows 10 / 11 x64。在线安装器需要联网下载核心程序；缺少的阅读环境和 Word 组件在使用时下载，组件准备好后可离线使用。历史完整离线版本仍可在发布记录中找到。' : '目前提供 Windows 10 / 11 的 64 位（x64）安装版。完整安装包包含所需的运行组件，安装时不必联网补齐依赖。暂不提供 macOS、Linux 或 ARM64 专用安装包。');
      document.querySelector('[data-release-status]').textContent = online ? '安装及首次准备缺少的组件时需要联网。已有旧版可在软件内检查更新。' : '完整离线安装包。已有旧版可在软件内检查更新。';
    } catch {
      document.querySelectorAll('[data-download]').forEach(link => link.href = releasePage);
      document.querySelectorAll('[data-release-version]').forEach(item => item.textContent = `${verifiedVersion} · 已核对`);
      document.querySelector('[data-release-status]').textContent = `版本查询暂不可用，当前展示已核对的 ${verifiedVersion} 安装包大小。点击下载进入 GitHub 最新版本页查看。`;
    } finally { clearTimeout(timer); }
  }
  loadRelease();
})();
