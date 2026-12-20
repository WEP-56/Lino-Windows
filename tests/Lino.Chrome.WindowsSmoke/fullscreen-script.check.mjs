import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const source=readFileSync(new URL('../../src/Lino.Windows/Engine/TabFullscreen.cs',import.meta.url),'utf-8');
const body=/const string LeaveFullscreenScript = """\s*([\s\S]*?)\s*""";/.exec(source)?.[1];
assert.ok(body,'locate production fullscreen-exit script');
const run=new Function('document',body);
let count=0;
assert.equal(run({fullscreenElement:null,exitFullscreen(){count++;return Promise.resolve();}}),false);
assert.equal(count,0);
assert.equal(run({fullscreenElement:{}}),false);
const doc={fullscreenElement:{},exitFullscreen(){assert.equal(this,doc);count++;return Promise.resolve();}};
assert.equal(run(doc),true);
assert.equal(count,1);
assert.equal(run({fullscreenElement:{},exitFullscreen(){return Promise.reject(new DOMException('Not fullscreen'));}}),true);
await new Promise(resolve=>setImmediate(resolve)); // rejected native Promise was handled
console.log('7 fullscreen script checks passed (DOM doubles, not WebView2).');
