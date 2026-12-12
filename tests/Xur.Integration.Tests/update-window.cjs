// Exercise the live subscription lifecycle and the authenticated skip action.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');

(async () => {
    const handlers = {}, subscriptions = [], updates = [], posts = [];
    const document = {
        hidden:false, querySelector:()=>null,
        addEventListener:(type,fn)=>{handlers[type]=fn;}
    };
    const window = {};
    const context = vm.createContext({window,document,queueMicrotask,console});
    for (const name of ['live','update-window'])
        vm.runInContext(fs.readFileSync('src/Xur.Control/wwwroot/'+name+'.js','utf8'),context);
    const settle = () => new Promise(resolve=>setImmediate(resolve));
    const live = window.xurLive;
    const stop = live.watch('updates',data=>updates.push(data));
    live.attach({async invokeMethodAsync(method,topics){
        assert.equal(method,'Subscribe');subscriptions.push([...topics]);
    }});
    await settle();
    assert.deepEqual(subscriptions,[['notice','updates']]);
    live.push('updates','first');await settle();
    const late=[];
    const remove=live.watch('updates',data=>late.push(data));
    await settle();
    assert.deepEqual(late,['first']);
    const gone=live.watch('updates',()=>late.push('removed'));
    gone();remove();await settle();
    assert.deepEqual(late,['first']);
    document.hidden=true;handlers.visibilitychange();await settle();
    document.hidden=false;handlers.visibilitychange();await settle();
    stop();await settle();
    live.push('updates','stale');await settle();
    assert.deepEqual(updates,['first']);
    assert.deepEqual(subscriptions.slice(-3),[[],['notice','updates'],['notice']]);

    const button={},message={},notice={dataset:{},hidden:false,querySelector:()=>message};
    const form={elements:{windowId:{value:'456'}},closest:()=>notice,querySelector:()=>button};
    const submit=()=>handlers.submit({target:form,preventDefault(){}});
    let finish;
    window.xurFetch=async(url,options)=>{
        assert.equal(url,'/api/updates');assert.equal(options.method,'POST');
        posts.push(JSON.parse(options.body));
        return new Promise(resolve=>{finish=resolve;});
    };
    const rejected=submit();finish({ok:false,json:async()=>({error:'This window has ended.'})});await rejected;
    assert.match(message.textContent,/ended/);assert(!button.disabled);
    const stale=submit();await submit();form.elements.windowId.value='789';finish({ok:true});await stale;
    assert(!notice.hidden,'A late skip must not hide a new window');
    const accepted=submit();finish({ok:true});await accepted;
    assert(notice.hidden);
    assert.deepEqual(posts,['456','456','789'].map(windowId=>({action:'skip',windowId})));
    console.log('Live subscriptions, visibility, stale skip, duplicate submits and error recovery passed.');
})().catch(error=>{console.error(error);process.exitCode=1;});
