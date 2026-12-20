// Runs the shipping script bodies with narrowly scoped DOM doubles. This is not a browser runtime test.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
const source=readFileSync(new URL('../../src/Lino.Windows/Engine/TabMedia.cs',import.meta.url),'utf-8');
const literal = key => {
    const match=(new RegExp('const string '+key+' = (?:"""\\s*([\\s\\S]*?)\\s*"""|"([^"]*)");')).exec(source);
    return match?.[1] ?? match?.[2] ?? assert.fail(key);
};
const element=(attributes={})=>({readyState:3,paused:false,ended:false,currentTime:3,volume:.65,muted:false,...attributes});
const noPreview=()=>{ throw new Error('Protected video must not allocate a canvas'); };
const execute=(operation,nodes,canvas=noPreview,delta=10,metadata,mute)=>new Function('document','delta','navigator','mute',
    literal('PickMedia')+(operation==='PreviewMedia'?'':literal('SeekWindow'))+literal(operation))({
    querySelectorAll:query=>{assert.equal(query,'video,audio');return nodes;},
    createElement:tag=>{assert.equal(tag,'canvas');return canvas();}
},delta,{mediaSession:{metadata}},mute);
assert.equal(execute('ProbeMedia',[]),null);
assert.equal(execute('ProbeMedia',[element({ended:true}), element({paused:true,currentTime:0})]),null);
assert.deepEqual(execute('ProbeMedia',[element({paused:true,videoWidth:100,videoHeight:100}),element({volume:.2})]),[true,false,.2,false,false,'']);
const active=element({videoWidth:1920,videoHeight:1080,muted:true});
assert.deepEqual(execute('ProbeMedia',[element(),active]),[true,true,.65,true,false,'']);
assert.deepEqual(execute('ProbeMedia',[element({paused:true,videoWidth:1920,videoHeight:1080})]),[false,true,.65,false,false,'']);
assert.equal(execute('ProbeMedia',[...Array(64).fill(element({ended:true})),active]),null);
assert.equal(execute('PreviewMedia',[element({videoWidth:1920,videoHeight:1080,mediaKeys:{}})]),null);
const canvas={getContext:()=>({drawImage:()=>{throw new DOMException('tainted','SecurityError');}})};
assert.equal(execute('PreviewMedia',[active],()=>canvas),null);
const scaled={getContext:()=>({drawImage:(image,x,y,w,h)=>assert.deepEqual([image,x,y,w,h],[active,0,0,384,216])}),
    toDataURL:(type,quality)=>{assert.deepEqual([type,quality],['image/jpeg',.7]);return 'jpeg';}};
assert.equal(execute('PreviewMedia',[active],()=>scaled),'jpeg');
const ranges=(...parts)=>({length:parts.length,start:i=>parts[i][0],end:i=>parts[i][1]});
assert.equal(execute('ProbeMedia',[element({paused:true,currentTime:0,duration:90,
    played:ranges([0,3]),seekable:ranges([0,90])})])[4],true,'a played session survives rewinding to zero');
const seekable=element({duration:90,currentTime:15,seekable:ranges([0,20],[30,90])});
assert.equal(execute('ProbeMedia',[seekable])[4],true);
assert.equal(execute('SeekMedia',[seekable]),true);
assert.equal(seekable.currentTime,20,'a skip stops at the current range boundary');
assert.equal(execute('SeekMedia',[seekable]),null,'does not jump a gap');
seekable.currentTime=35;
assert.equal(execute('SeekMedia',[seekable],noPreview,-10),true);
assert.equal(seekable.currentTime,30,'backward skip does not jump to a different range');
seekable.currentTime=50;
assert.equal(execute('SeekMedia',[seekable]),true);
assert.equal(seekable.currentTime,60,'skip advances ten seconds inside the current range');
for (const unusable of [
    element({duration:Infinity,seekable:ranges([0,20])}),
    element({duration:90,seekable:ranges([10,20])}),
    element({duration:90,seekable:ranges([0,20]),mediaKeys:{}}),
]) {
    assert.equal(execute('ProbeMedia',[unusable])[4],false);
    const before=unusable.currentTime;
    assert.equal(execute('SeekMedia',[unusable]),null);
    assert.equal(unusable.currentTime,before,'unavailable seek has no effect');
}
const title=(value)=>execute('ProbeMedia',[active],noPreview,10,{title:value})[5];
assert.equal(title('  Example track  '),'Example track','title follows the page’s Media Session');
assert.equal(title(23),'','non-string title falls back to the tab name');
assert.equal(title('Track\n\u202EName'),'Track  Name','metadata strips control and direction overrides');
assert.equal(title('x'.repeat(800)).length,160,'metadata length is bounded');
assert.equal(title('x'.repeat(159)+'😀'),'x'.repeat(159),'a cut surrogate does not reach WPF');
const other=element({paused:true,volume:.11});
const playing=element({volume:.43});
assert.equal(execute('SetMuteMedia',[other,playing],noPreview,10,undefined,true),true);
assert.equal(playing.muted,true,'mute touches the selected media element');
assert.equal(other.muted,false,'mute does not touch a different element');
assert.equal(playing.volume,.43,'mute does not rewrite the volume');
assert.equal(execute('SetMuteMedia',[other,playing],noPreview,10,undefined,false),true);
assert.equal(playing.muted,false,'unmute restores sound at the existing volume');
assert.equal(execute('SetMuteMedia',[],noPreview,10,undefined,true),null,'missing element cannot be muted');
console.log('39 DOM-double media assertions passed; Windows runtime not exercised.');
