import fs from 'node:fs/promises';
import path from 'node:path';
import {pathToFileURL} from 'node:url';
let raw='';for await(const b of process.stdin)raw+=b;
const cfg=JSON.parse(raw),{root,apiBase,token,userId,output}=cfg;
process.env.VITE_API_BASE_URL=apiBase;process.env.VITE_SIGNALR_HUB_URL=apiBase;
const frontend=path.join(root,'frontend/thanh-minh-smart-pool');
const {createServer}=await import(pathToFileURL(path.join(frontend,'node_modules/vite/dist/node/index.js')));
const {chromium}=await import(pathToFileURL(process.env.SMARTPOOL_PLAYWRIGHT_MODULE||path.join(root,'backend/.test-runtime/ui-test/node_modules/playwright-core/index.mjs')));
const server=await createServer({root:frontend,mode:'camera-test',logLevel:'error',server:{host:'127.0.0.1',port:0}});await server.listen();
const browser=await chromium.launch({channel:'chrome',headless:true});
let page;const errors=[];
try{
 const context=await browser.newContext({viewport:{width:1440,height:1000}});
 await context.addInitScript(({token,userId})=>sessionStorage.setItem('thanh-minh-auth-session',JSON.stringify({state:{session:{id:userId,role:'ADMIN',roles:['ADMIN'],username:'AI NFR test operator',accessToken:token,expiresAtUtc:new Date(Date.now()+600000).toISOString()}},version:0})),{token,userId});
 page=await context.newPage();page.on('pageerror',e=>errors.push(e.message));
 await page.goto(new URL('/admin/safety/list-camera',server.resolvedUrls.local[0]).href);
 await page.waitForFunction(async()=>(await import('/src/services/signalrClient.js')).getSignalRConnection().state==='Connected',null,{timeout:30000});
 await page.evaluate(()=>{
  window.__nfr={frames:[],metadata:[],alerts:[]};
  const attach=()=>document.querySelectorAll('video').forEach(v=>{
   if(v.dataset.nfrObserved)return;v.dataset.nfrObserved='true';
   const cb=(now,m)=>{window.__nfr.frames.push({performanceMs:now,utcMs:performance.timeOrigin+now,mediaTime:m.mediaTime,rtpTimestamp:m.rtpTimestamp,width:m.width,height:m.height});v.requestVideoFrameCallback(cb);};
   if(v.requestVideoFrameCallback)v.requestVideoFrameCallback(cb);
  });new MutationObserver(attach).observe(document.body,{childList:true,subtree:true});attach();
 });
 await page.evaluate(async()=>{const h=(await import('/src/services/signalrClient.js')).getSignalRConnection();
  h.on('camera_analysis',data=>window.__nfr.metadata.push({utcMs:Date.now(),performanceMs:performance.now(),data}));
  window.__nfr.reconnect=[];h.onreconnecting(()=>window.__nfr.reconnect.push({event:'reconnecting',utcMs:Date.now(),performanceMs:performance.now()}));h.onreconnected(()=>window.__nfr.reconnect.push({event:'reconnected',utcMs:Date.now(),performanceMs:performance.now()}));
  for(const event of ['alert_created','alert_escalated'])h.on(event,data=>window.__nfr.alerts.push({event,utcMs:Date.now(),data}));
 });
 await page.waitForFunction(()=>document.querySelector('video')?.videoWidth>0,null,{timeout:45000});
 await new Promise(r=>setTimeout(r,6000));
 if(cfg.mode==='lifecycle'){
  await fs.writeFile(path.join(output,'lifecycle-browser-ready.json'),JSON.stringify({utcMs:Date.now()}));
  let restored=null;const deadline=Date.now()+100000;
  while(Date.now()<deadline&&!restored){try{restored=JSON.parse(await fs.readFile(path.join(output,'lifecycle-server-restarted.json'),'utf8'));}catch{}if(!restored)await new Promise(r=>setTimeout(r,250));}
  if(!restored)throw Error('Restarted backend did not signal fresh model metadata');
  await page.waitForFunction(async()=>(await import('/src/services/signalrClient.js')).getSignalRConnection().state==='Connected',null,{timeout:30000});
  const since=Date.parse(restored.utc);
  await page.waitForFunction(since=>window.__nfr.metadata.some(x=>x.utcMs>since),since,{timeout:30000});
  await page.waitForFunction(since=>window.__nfr.frames.filter(x=>x.utcMs>since).length>=3,since,{timeout:30000});
 }
 const data=await page.evaluate(()=>window.__nfr);
 if(data.frames.length<2)throw Error('Real WebRTC produced fewer than two decoded browser frames');
 if(!data.metadata.some(x=>x.data.cameraId===cfg.cameraId))throw Error('No SignalR metadata for the isolated test camera');
 await page.screenshot({path:path.join(output,cfg.mode==='lifecycle'?'frontend-recovery.png':'frontend-live.png'),fullPage:true});
 await fs.writeFile(path.join(output,cfg.mode==='lifecycle'?'lifecycle-browser.json':'browser.json'),JSON.stringify({level:'Real frontend + API + SignalR + WebRTC; unlabelled video; no accuracy assertion',...data,errors},null,2));
 console.log(JSON.stringify({decodedVideoFrames:data.frames.length,metadataMessages:data.metadata.length,pageErrors:errors.length}));
 if(errors.length)throw Error('Frontend page errors observed');
}catch(error){if(page)await page.screenshot({path:path.join(output,'frontend-failure.png'),fullPage:true}).catch(()=>{});throw error;}
finally{await browser.close();await server.close();}
