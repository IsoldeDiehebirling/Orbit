'use strict';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const root=path.join(__dirname,'../../web');
const read=f=>fs.readFileSync(path.join(root,f),'utf8');
for(const f of ['mini.js','mini.css','prism-mini.css'])assert(!fs.existsSync(path.join(root,f)));
const index=read('index.html');
assert(!/id="mini"|mini\.(js|css)|ic-compact|迷你监控|data-act="mini"/.test(index));
for(const file of fs.readdirSync(root).filter(f=>/\.(js|css|html)$/.test(f))){
 assert(!/compactToggle|MiniMonitor|悬浮窗|迷你窗口|迷你监控|compactKey|miniRestore|miniPin|#mini\b/.test(read(file)),file);
}
assert.match(index,/data-act="minimize"/);assert.match(index,/data-win="maximize"/);
console.log('PASS no legacy floating-window assets, markup, selectors, controls or message emitters');
