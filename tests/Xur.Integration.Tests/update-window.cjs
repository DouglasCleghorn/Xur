// Exercise the static Razor notice and refresh races without a host.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const script = fs.readFileSync('src/Xur.Control/wwwroot/update-window.js', 'utf8');

(async () => {
    let timer, delay, visibility, current, next = '', reject = false, offline = false, pending;
    const posts = [], reads = [];
    function fragment(id) {
        const button = { disabled:false }, message = { textContent:'' };
        const form = { elements:{windowId:{value:id}}, querySelector:()=>button,
            addEventListener:(_,callback)=>{form.submit=()=>callback({preventDefault(){}});} };
        return {hidden:!id, dataset:{ready:'true'}, button, message, form,
            querySelector(selector){return selector==='form'?this.form:selector==='time'?null:this.message;},
            get childNodes(){return [this.form,this.message,this.button];},
            replaceChildren(...nodes){[this.form,this.message,this.button]=nodes;}};
    }
    current=fragment('123');
    const document = { hidden:false, getElementById:()=>current, addEventListener:(_,callback)=>{visibility=callback;} };
    const request = async (url,options={}) => {
        if(offline)throw Error('offline');
        if(options.method==='POST'){
            assert.equal(url,'/api/updates');
            const body=JSON.parse(options.body);
            assert.equal(body.action,'skip');
            posts.push(body.windowId);
            return {ok:!reject,json:async()=>({error:'This window has ended or changed.'})};
        }
        assert.match(url,/^\/updates\/notice\?shown=\d*$/);
        reads.push(url);
        if(pending)return new Promise(resolve=>{pending.resolve=resolve;});
        return {ok:true,status:url.endsWith('shown='+next)?204:200,text:async()=>next};
    };
    class DOMParser { parseFromString(id){return {getElementById:()=>fragment(id)};} }
    vm.runInNewContext(script, {window:{xurFetch:request},document,DOMParser,
        setTimeout:(callback,ms)=>{timer=callback;delay=ms;return 1;},clearTimeout:()=>{timer=null;}});
    assert.equal(reads.length,0,'A rendered page performs no initial status fetch');
    assert.equal(delay,5000);
    const region=current;
    await timer();assert(current.hidden);assert.equal(delay,30000);
    next='456';await timer();assert(!current.hidden);
    assert.equal(current,region,'New notices keep the existing live region');
    const previous=current.form;
    await timer();assert.equal(current.form,previous,'204 keeps the existing form');
    reject=true;await current.form.submit();
    assert.match(current.message.textContent,/ended or changed/);assert(!current.button.disabled);
    reject=false;pending={};const refresh=timer();
    await current.form.submit();assert(current.hidden);
    pending.resolve({ok:true,status:200,text:async()=>'456'});await refresh;
    assert(current.hidden,'An older fragment cannot resurrect a skipped notice');
    pending=null;document.hidden=true;visibility();assert.equal(timer,null);
    next='789';document.hidden=false;visibility();await new Promise(resolve=>setImmediate(resolve));
    assert(!current.hidden);assert.equal(current.form.elements.windowId.value,'789');
    offline=true;await current.form.submit();
    assert.match(current.message.textContent,/Connection interrupted/);assert(!current.button.disabled);
    await timer();assert(!current.hidden);
    assert.deepEqual(posts,['456','456']);
    console.log('Static notice, idle refresh, unchanged response, stale fragment, authenticated skip path, visibility and outage checks passed.');
})().catch(error=>{console.error(error);process.exitCode=1;});
