// Exercise the real configuration client without a browser or external assets.
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const elements=new Map(),subscriptions=new Map();
function element(id){
 if(!elements.has(id))elements.set(id,{hidden:false,disabled:true,checked:false,value:'',textContent:'',listeners:{},
  addEventListener(type,callback){this.listeners[type]=callback;},replaceChildren(){this.innerHTML='';},focus(){},select(){}});
 return elements.get(id);
}
const page={querySelector(){return {value:'fixture-csrf'};}};
let runtime={mode:'Container',stage:'Ready'},state='Running';const calls=[];
const context={document:{hidden:false,querySelector(){return page;},getElementById:element},
 window:{addEventListener(){},xurLive:{watch(topic,receive){subscriptions.set(topic,receive);}}},navigator:{clipboard:{async writeText(){}}},Date,Error,JSON,console,
 setTimeout(callback,delay){assert(delay>0);context.expire=callback;return 1;},clearTimeout(){context.expire=null;}};
context.window.fetch=async(path,options={})=>{
 calls.push({path,...options});let data;
 const route=path.split('/').pop();
 if(route==='runtime'){
  if(options.method==='POST')runtime={mode:'Container',target:JSON.parse(options.body).mode,stage:'Preparing'};
  data={...runtime};
 }else if(route==='storage')data={allDrives:true,models:true,folders:[],fullHostAccess:false};
 else if(route==='status')data={state,enabled:true,installed:true,workloadId:'same-t3'};
 else if(route==='pair')data={url:'http://same-host:3773/pair#token=fixture',expiresAt:new Date(Date.now()+300000).toISOString(),qr:'<svg></svg>'};
 else throw Error('Unexpected API: '+path);
 return {ok:true,async json(){return data;}};
};
const find=id=>element('t3-'+id);
async function settle(){for(let i=0;i<4;i++)await new Promise(resolve=>setImmediate(resolve));}
async function publish(){
 await subscriptions.get('t3-runtime')({...runtime});
 await subscriptions.get('t3')({state,enabled:true,installed:true,workloadId:'same-t3'});
 await settle();
}
(async()=>{
 vm.runInNewContext(fs.readFileSync('src/Xur.Control/wwwroot/t3-code.js','utf8'),context);
 await publish();
 assert.equal(find('runtime-mode').value,'Container');
 await find('pair').listeners.click();const link=find('link').value;
 assert.ok(link.includes('same-host:3773'));
 runtime={mode:'Container',stage:'Switching',target:'Native'};
 await subscriptions.get('t3')({state:'Stopped',enabled:true,installed:true,workloadId:'same-t3'});
 assert.equal(find('link').value,link,'The stopped frame can arrive before the runtime switch');
 await subscriptions.get('t3')(null,true);
 assert.equal(find('error').hidden,false);
 runtime={mode:'Container',stage:'Ready'};
 await publish();
 assert.equal(find('error').hidden,true);
 assert.equal(find('link').value,link);
 find('runtime-mode').value='Native';find('runtime-mode').listeners.change();
 await find('runtime-form').listeners.submit({preventDefault(){}});
 const request=calls.find(c=>c.path.endsWith('/runtime')&&c.method==='POST');
 assert.deepEqual(JSON.parse(request.body),{mode:'Native'});
 assert.equal(request.headers.RequestVerificationToken,'fixture-csrf');
 assert.equal(find('runtime-mode').disabled,true);
 state='Stopped';runtime={mode:'Native',target:'Native',stage:'Switching'};
 await publish();
 assert.equal(find('link').value,link,'A temporary handoff must not discard an outstanding pairing link');
 assert.equal(find('storage-save').disabled,true);
 runtime={mode:'Native',stage:'Ready'};state='Running';await publish();
 assert.equal(find('runtime-mode').value,'Native');
 assert.equal(find('runtime-mode').disabled,false);
 assert.equal(find('link').value,link);
 runtime={mode:'Native',stage:'Failed',error:'Previous runtime restored.'};await publish();
 assert.equal(find('runtime-error').hidden,false);
 assert.equal(find('runtime-error').textContent,'Previous runtime restored.');
 context.expire();
 assert.equal(find('link').value,'');
 assert.match(find('message').textContent,/expired/);
 state='Paused for storage';await publish();
 assert.match(find('stopped').textContent,/restart after the storage move/);
 assert.equal(find('enabled').checked,true);
 assert.equal(find('pair').disabled,true);
 console.log('T3 runtime UI: mode selection, authenticated request, progress, pairing retention and recovery passed.');
})().catch(error=>{console.error(error);process.exitCode=1;});
