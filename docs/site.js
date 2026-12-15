(() => {
  'use strict';
  const repo = 'wujianqin0000/inkstone-markdown';
  const releasePage = `https://github.com/${repo}/releases/latest`;
  const verifiedVersion = document.querySelectorAll('[data-release-version]')[0].textContent.trim();
  const formatSize = bytes => bytes < 1048576 ? `${(bytes / 1024).toFixed(0)} KiB` : `${(bytes / 1048576).toFixed(1)} MiB`;
  const demo = document.querySelector('.app-window');
  const editor = demo.querySelector('textarea');
  const pane = demo.querySelector('.demo-source');
  const article = demo.querySelector('.document');
  const headings = [...demo.querySelectorAll('aside a')];
  const original = [...article.children].map(element => {
    const marker = {H2:'# ',H3:'## ',BLOCKQUOTE:'> '}[element.tagName] || '';
    return element.matches('img') ? '![江南山水](journal.webp)' : marker + element.textContent;
  }).join('\n\n');
  editor.value = original;

  // Only a small, local Markdown example. User input is never inserted as HTML or fetched.
  function renderPreview() {
    const fragment = document.createDocumentFragment();
    let n = 0;
    for (const line of editor.value.split('\n')) {
      if (!line.trim()) continue;
      const match = /^(#{1,3}|>|[-*])\s+(.*)/.exec(line);
      const tag = match ? {'#':'h2','##':'h3','###':'h4','>':'blockquote','-':'li','*':'li'}[match[1]] : 'p';
      const element = document.createElement(tag);
      if (line.trim() === '![江南山水](journal.webp)') {
        const art = new Image(1300,433);
        art.src = 'site-assets/journal.webp';
        art.alt = '江南山水';
        art.className = 'art';
        fragment.append(art);
        continue;
      }
      if ((tag === 'h2' || tag === 'h3') && headings[n]) {
        const link = headings[n++];
        link.textContent = match[2];
        element.id = link.hash.slice(1);
      }
      const body = match ? match[2] : line;
      body.split('**').forEach((part,index,pieces) => {
        if (index % 2 && index < pieces.length-1) {
          const bold = document.createElement('strong');
          bold.textContent = part;
          element.append(bold);
        } else element.append(index%2 ? '**' + part : part);
      });
      fragment.append(element);
    }
    headings.forEach((link,index) => link.hidden = index >= n);
    article.replaceChildren(fragment);
    updateOutline();
  }
  function updateOutline() {
    let current = headings[0];
    for (const link of headings) {
      const section = article.querySelector(link.hash);
      if (section && section.getBoundingClientRect().top < article.getBoundingClientRect().top + 64) current = link;
    }
    if (article.scrollTop && article.scrollHeight - article.scrollTop - article.clientHeight < 3)
      current = headings.filter(link => !link.hidden).at(-1);
    headings.forEach(link => link === current ? link.setAttribute('aria-current','location') : link.removeAttribute('aria-current'));
  }
  article.addEventListener('scroll',updateOutline,{passive:true});
  headings.forEach(link => link.addEventListener('click',event => {
    event.preventDefault();
    const target = article.querySelector(link.hash);
    if (target) article.scrollTop = link === headings[0] ? 0 :
      article.scrollTop + target.getBoundingClientRect().top - article.getBoundingClientRect().top - 24;
  }));
  function setMode(mode) {
    const edit = mode === 'edit';
    demo.dataset.demoMode = mode;
    pane.hidden = !edit;
    const label = demo.querySelector('[data-mode-label]');
    label.lastChild.textContent = edit ? '编辑模式 · 本地试写' : '阅读模式';
    label.querySelector('use').setAttribute('href',edit ? '#pen' : '#book');
    demo.querySelectorAll('[data-mode]').forEach(item => item.setAttribute('aria-pressed',String(item.dataset.mode === mode)));
    if (edit) editor.focus({preventScroll:true});
    updateOutline();
  }
  demo.querySelectorAll('[data-mode]').forEach(btn => btn.addEventListener('click',()=>setMode(btn.dataset.mode)));
  document.querySelector('[data-try]').addEventListener('click',event=>{
    event.preventDefault();
    setMode('edit');
    demo.scrollIntoView({block:'nearest'});
  });
  editor.addEventListener('input',renderPreview);
  editor.addEventListener('scroll',()=>{
    if (!pane.hidden) article.scrollTop = editor.scrollTop / Math.max(1,editor.scrollHeight-editor.clientHeight) * (article.scrollHeight-article.clientHeight);
  });
  demo.querySelector('#reset').addEventListener('click',()=>{
    editor.value=original;
    editor.scrollTop=article.scrollTop=0;
    renderPreview();
    editor.focus({preventScroll:true});
  });

  const formats = {
    share:['发一个链接，对方就能读。','在墨阅中点击“分享”，生成有效期为 1 天、3 天或 7 天的网页链接。双方都无需登录。','确认后正文和图片会上传至 DropHTML。请勿分享敏感内容。','江南行记.html','链接已复制'],
    html:['存成一个文件，离线也能读。','将样式、已读取的图片、公式字体和流程图嵌入同一个 HTML 文件。换台电脑，打开浏览器就能查看。','适合个人归档。导出在本地完成，不上传网页。','江南行记.html','单文件 HTML'],
    pdf:['把版面固定在纸上。','导出时选择 A4 纵向或横向。文章用纵向排版，宽表格或流程图可以横向展开。','适合打印讲义、递交报告和跨设备阅读。','江南行记.pdf','A4 · PDF'],
    word:['留一份能继续改的文档。','导出为 DOCX。标题、正文、表格和支持的数学公式可以继续编辑，Mermaid 流程图以图片保留。','首次导出时按需下载转换组件，无需安装 Microsoft Word。','江南行记.docx','可编辑 Word']
  };
  const tabs=[...document.querySelectorAll('[data-format]')];
  const sample=document.querySelector('.sample');
  let activeFormat='share', archive='https://github.com/' + repo + '/releases/download/v1.0.12/Inkstone-1.0.12-Export-Examples.zip';
  function selectFormat(button,focus=false) {
    activeFormat=button.dataset.format;
    tabs.forEach(tab=>{tab.setAttribute('aria-selected',String(tab===button));tab.tabIndex=tab===button?0:-1;});
    document.querySelector('#format-panel').setAttribute('aria-labelledby',button.id);
    document.querySelector('.paper-stage').dataset.show=activeFormat;
    ['format-title','format-description','format-note','paper-type','paper-bottom'].forEach((part,index)=>{
      document.querySelector('[data-'+part+']').textContent=formats[activeFormat][index];
    });
    const share = activeFormat === 'share';
    sample.href=share?'journal.html':archive;
    sample.querySelector('span').textContent=share?'打开网页示例':'下载三种格式示例（ZIP）';
    document.querySelector('.tag use').setAttribute('href',share?'#share':'#check');
    if(focus)button.focus();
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
      if (release.draft || release.prerelease || !tag || !url || url.origin !== 'https://github.com' || url.pathname !== expectedPath + installer.name || url.search || url.hash || url.username || url.password || !Number.isSafeInteger(installer.size) || installer.size <= 0) throw new Error('Unexpected release information');
      document.querySelectorAll('[data-download]').forEach(link => {link.href = url.href; link.setAttribute('aria-label', `下载墨阅 ${tag} Windows x64 安装包`);});
      document.querySelectorAll('[data-release-version]').forEach(item => item.textContent = tag.startsWith('v') ? tag : 'v' + tag);
      const core = assets.find(asset => asset.name === `Inkstone-Core-${tag.replace(/^v/, '')}-x64.zip`);
      const online = Boolean(core);
      document.querySelectorAll('[data-release-size]').forEach(item => {
        item.textContent = `安装包 ${formatSize(installer.size)}`;
        item.title = `${tag} · ${installer.size.toLocaleString('zh-CN')} 字节`;
      });
      document.querySelectorAll('[data-package-note]').forEach(item => item.textContent = online
        ? `安装时另下载${Number.isSafeInteger(core.size) && core.size > 0 ? '约 ' + formatSize(core.size) + ' ' : ''}核心程序，缺少的组件按需获取。`
        : '完整包已包含离线运行组件，安装时无需下载缺少的依赖。');
      const examples = assets.find(item => item.name === 'Inkstone-' + tag.replace(/^v/, '') + '-Export-Examples.zip');
      if (examples && examples.browser_download_url === 'https://github.com' + expectedPath + examples.name) {
        archive = examples.browser_download_url;
        if (activeFormat !== 'share') sample.href = archive;
      }
      document.querySelector('[data-release-status]').textContent = online ? '安装及首次准备缺少的组件时需要联网。已有旧版可在软件内检查更新。' : '完整离线安装包。已有旧版可在软件内检查更新。';
    } catch {
      document.querySelectorAll('[data-download]').forEach(link => link.href = releasePage);
      document.querySelectorAll('[data-release-version]').forEach(item => item.textContent = verifiedVersion + " · 已核对");
      document.querySelector('[data-release-status]').textContent = `版本查询暂不可用，当前展示已核对的 ${verifiedVersion} 安装包大小。点击下载进入 GitHub 最新版本页查看。`;
    } finally { clearTimeout(timer); }
  }
  loadRelease();
})();
