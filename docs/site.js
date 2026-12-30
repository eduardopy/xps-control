// Everything in the preview is a capture from DemoHardware. It never reads the device.
const pages = [
  ['Home', 'Live readings, power modes, CPU boost and refresh rate'],
  ['Battery', 'Battery life, health, overnight drain and sleep settings'],
  ['Display', 'Display profiles, brightness and Intel picture settings'],
  ['Devices', 'Sound, microphone and touchpad controls'],
  ['Apps', 'Background software, update checks and startup apps'],
  ['Settings', 'Restore settings, mode editor and charger preferences']
];
const byId = id => document.getElementById(id);
const screenImage = byId('screen');
const zoom = byId('zoom');
const viewer = byId('large');
const theme = byId('theme');
let page = 0;
let dark = true;

const hotspots = pages.map(([name], i) => {
  const button = document.createElement('button');
  button.style.top = ((i === 5 ? 560 : 8 + i * 56) / 620 * 100) + '%';
  button.setAttribute('aria-label', 'Preview ' + name);
  button.title = 'Preview ' + name;
  button.onclick = () => show(i);
  byId('sections').append(button);
  return button;
});

function show(index) {
  page = (index + pages.length) % pages.length;
  const [name, alt] = pages[page];
  const path = 'assets/' + (dark ? 'dark-' : 'light-') + name.toLowerCase() + '.png';
  screenImage.src = path;
  screenImage.alt = alt + ' on the simulated laptop';
  zoom.href = path;
  byId('current').firstChild.textContent = name + ' ';
  byId('current').querySelector('small').textContent = (page + 1) + ' / ' + pages.length;
  hotspots.forEach((button, i) => button.setAttribute('aria-pressed', String(i === page)));
  byId('caption').textContent = name + ' · ' + (page + 1) + ' / ' + pages.length;
  byId('detail').src = path;
  byId('detail').alt = screenImage.alt;
}
function enlarge(event) {
  if (!viewer.showModal || event.metaKey || event.ctrlKey || event.shiftKey) return;
  event.preventDefault();
  show(Number(event.currentTarget.dataset.page ?? page));
  viewer.showModal();
}
zoom.onclick = enlarge;
document.querySelectorAll('.preview-link').forEach(link => link.onclick = enlarge);
byId('prev').onclick = byId('earlier').onclick = () => show(page - 1);
byId('next').onclick = byId('later').onclick = () => show(page + 1);
theme.onclick = () => {
  dark = !dark;
  theme.title = dark ? 'Show light preview' : 'Show dark preview';
  theme.setAttribute('aria-label', theme.title);
  theme.querySelector('use').setAttribute('href', dark ? '#sun' : '#moon');
  show(page);
};
byId('close').onclick = () => viewer.close();
viewer.addEventListener('click', event => {
  if (event.target !== viewer) return;
  const box = viewer.getBoundingClientRect();
  if (event.clientX < box.left || event.clientX > box.right ||
      event.clientY < box.top || event.clientY > box.bottom) viewer.close();
});
for (const element of [viewer, byId('preview')]) {
  element.addEventListener('keydown', event => {
    if (event.key === 'ArrowLeft') show(page - 1);
    if (event.key === 'ArrowRight') show(page + 1);
  });
}
show(0);

const verify = byId('verify');
function reveal() {
  if (location.hash === '#verify') verify.open = true;
}
reveal();
window.addEventListener('hashchange', reveal);
document.querySelector('.warning').addEventListener('click', () => verify.open = true);

const picker = byId('check-file');
const result = byId('result');
picker.onchange = async () => {
  const file = picker.files[0];
  result.className = 'bad';
  result.textContent = '';
  if (!file) return;
  if (file.size !== 374784) {
    result.textContent = 'Different file size. This is not the published v0.13.0 build.';
    return;
  }
  try {
    const bytes = await crypto.subtle.digest('SHA-256', await file.arrayBuffer());
    if (picker.files[0] !== file) return;
    const digest = Array.from(new Uint8Array(bytes), x => x.toString(16).padStart(2, '0')).join('');
    if (digest === byId('hash').textContent.trim()) {
      result.className = '';
      result.textContent = 'SHA-256 matches the published v0.13.0 build.';
    } else {
      result.textContent = 'Checksum mismatch. Do not run this file.';
    }
  } catch {
    result.textContent = 'Could not check the file. Compare its SHA-256 in PowerShell with Get-FileHash.';
  }
};
