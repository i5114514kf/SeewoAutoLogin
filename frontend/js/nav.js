// nav.js — 页面导航、侧栏指示条、右下角加号 FAB。依赖：core.js、ui.js。

// ===== Navigation =====
function navigate(page) {
  closeFab();
  state.currentPage = page; state.selectedId = null;
  // 供 CSS 判断「当前在哪一页」（右下角加号只在账号列表出现）
  document.body.dataset.page = page;
  document.querySelectorAll('.nav-item').forEach(el => el.classList.toggle('active', el.dataset.page === page));
  document.querySelectorAll('.page').forEach(el => el.classList.toggle('active', el.id === 'page-' + page));
  const t = { accounts:'账号列表', add:'添加账号', qr:'扫码登录', settings:'设置', history:'登录记录', troubleshoot:'疑难解答', about:'关于' };
  // 注意：操作栏里凡是要「先选中账号」的按钮，都必须出现在 updateActionButtons 的 id 列表里，
  // 否则它会一直停在 HTML 初始的 disabled 上，选中账号也点不动。
  document.getElementById('pageTitle').textContent = t[page] || '';
  if (page === 'accounts') renderAccounts();
  if (page === 'settings') { send({ type: 'get-credential-lifetime' }); send({ type: 'get-switch-pin' }); }
  if (page === 'history') loadLoginHistory();
  if (page === 'troubleshoot') loadTroubleshoot();
  moveNavIndicator();
}

// ===== FAB：新增账号（加号旋转 45° + 二级菜单）=====
function closeFab() {
  const group = document.getElementById('fabGroup');
  const btn = document.getElementById('fabBtn');
  if (group) group.classList.remove('open');
  if (btn) { btn.classList.remove('open'); btn.setAttribute('aria-expanded', 'false'); }
}
document.addEventListener('click', function(e) {
  // 教程进行中由教程自己控制加号菜单的展开状态，避免点「下一步」时被这里顺手收起
  if (window.__tourActive) return;
  const group = document.getElementById('fabGroup');
  if (group && group.classList.contains('open') && !group.contains(e.target)) closeFab();
});
document.addEventListener('keydown', function(e) { if (e.key === 'Escape') closeFab(); });

// ===== 侧边栏指示条 =====
function moveNavIndicator() {
  var nav = document.querySelector('nav');
  var ind = document.getElementById('navIndicator');
  var active = document.querySelector('.nav-item.active');
  if (!nav || !ind) return;
  if (!active) { ind.style.opacity = '0'; return; }
  var nr = nav.getBoundingClientRect();
  var ar = active.getBoundingClientRect();
  var h = Math.min(ar.height * 0.5, 20);
  ind.style.height = h + 'px';
  ind.style.opacity = '1';
  ind.style.transform = 'translateY(' + (ar.top - nr.top + (ar.height - h) / 2) + 'px)';
}
window.addEventListener('resize', moveNavIndicator);
// 首次加载时把指示条摆到位（字体加载完尺寸才准，所以两帧后再量一次）
