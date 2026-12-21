// Real API/Hub/PostgreSQL/WebRTC; deliberate response delay, offline transport and speech stub are declared controls.
import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import {appendFileSync} from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
let input='';for await(const chunk of process.stdin) input+=chunk;
const {apiBase,identities,root,output,cameraId,overlayOnly=false,listActionsOnly=false,scenario="full"}=JSON.parse(input);
process.env.VITE_API_BASE_URL=apiBase;process.env.VITE_SIGNALR_HUB_URL=apiBase;process.env.VITE_SAFETY_TEST_AUDIO='true';
if(overlayOnly)process.env.VITE_CAMERA_DIAGNOSTICS='true';
const frontend=path.join(root,'frontend/thanh-minh-smart-pool');
const fixtureImage=await fs.readFile(path.join(frontend,'src/assets/anh-be-boi.jpg'));
const {createServer}=await import(pathToFileURL(path.join(frontend,'node_modules/vite/dist/node/index.js')).href);
const {chromium}=await import(pathToFileURL(path.join(root,'backend/.test-runtime/ui-test/node_modules/playwright-core/index.mjs')).href);
const server=await createServer({root:frontend,mode:'camera-test',logLevel:'error',server:{host:'127.0.0.1',port:0}});await server.listen();
const browser=await chromium.launch({channel:'chrome',headless:true,timeout:45000});
const checks=[],errors=[],cancelIds=[],ackIds=[],contexts=[];let guard;
checks.push=(...messages)=>{const count=Array.prototype.push.apply(checks,messages);for(const message of messages)appendFileSync(path.join(output,'progress.log'),message+'\n');return count;};
const auth=identities.LIFEGUARD.token;
async function api(endpoint,method='POST',body){const response=await fetch(apiBase+endpoint,{method,headers:{Authorization:`Bearer ${auth}`,...(body?{'Content-Type':'application/json'}:{})},body:body?JSON.stringify(body):undefined});const text=await response.text();return {status:response.status,data:text?JSON.parse(text):null};}
async function risk(episode,severity='WARNING'){const r=await api(`/test/edge/risk/${severity}?episode=${episode}`);assert.equal(r.status,200);return r.data.alert;}
async function cancel(alert){const r=await api(`/api/alerts/${alert.id}/cancel`,'PATCH',{expectedSeverity:alert.severity});assert.equal(r.status,200);cancelIds.push(alert.id);}
async function automaticallyCancelled(alert){
 const deadline=Date.now()+6000;let result;
 do{result=(await api(`/api/alerts/${alert.id}`,'GET')).data;if(result.status==='CANCELLED')break;await wait(100);}while(Date.now()<deadline);
 assert.equal(result.status,'CANCELLED');assert.equal(result.handledBy,null);assert.ok(result.handledAt);assert.equal(result.incidentId,null);cancelIds.push(alert.id);
}
const popup=page=>page.getByRole('alertdialog',{name:'Cảnh báo an toàn'});
const dialog=page=>page.getByRole('dialog').filter({hasText:'Camera LIVE'});
const wait=ms=>new Promise(resolve=>setTimeout(resolve,ms));
async function connected(page){await page.waitForFunction(async()=>{const m=await import('/src/services/signalrClient.js');return m.getSignalRConnection().state==='Connected';});}
async function newPage(role,{noSpeech=false}={}){
 const context=await browser.newContext();contexts.push(context);
 await context.route('https://example.test/**',route=>route.fulfill({contentType:'image/jpeg',body:fixtureImage}));
 await context.addInitScript(({role,identity,noSpeech})=>{
  sessionStorage.setItem('thanh-minh-auth-session',JSON.stringify({state:{session:{id:identity.id,role,roles:[role],username:'Edge '+role,accessToken:identity.token,expiresAtUtc:new Date(Date.now()+600000).toISOString()}},version:0}));
  window.__spoken=[];window.__plays=0;window.__peers=[];window.__invocations=[];window.__riskPixelPaints=0;
  // Axios errors can contain Authorization in their config. Keep the warning
  // message and page-error assertions without serializing credential-bearing objects.
  const warn=console.warn;console.warn=(...args)=>warn(...args.map(x=>typeof x==='string'?x:x?.message||String(x)));
  if(noSpeech){delete window.speechSynthesis;}else{Object.defineProperty(window,'speechSynthesis',{value:{getVoices:()=>[],speak:x=>window.__spoken.push(x.text),cancel(){}},configurable:true});window.SpeechSynthesisUtterance=class{constructor(text){this.text=text;}};}
  const nativePlay=HTMLMediaElement.prototype.play;HTMLMediaElement.prototype.play=function(){if(this.tagName==='AUDIO'){window.__plays++;return Promise.resolve();}return nativePlay.call(this);};
  const callback=HTMLVideoElement.prototype.requestVideoFrameCallback;HTMLVideoElement.prototype.requestVideoFrameCallback=function(fn){return callback.call(this,(now,metadata)=>{window.__latestVideoRtp=metadata.rtpTimestamp;return fn(now,metadata);});};
  const Peer=window.RTCPeerConnection;window.RTCPeerConnection=class extends Peer{constructor(...args){super(...args);window.__peers.push(this);}};
  const clear=CanvasRenderingContext2D.prototype.clearRect;CanvasRenderingContext2D.prototype.clearRect=function(...args){this.canvas.__riskBoxes=[];return clear.apply(this,args);};
  const stroke=CanvasRenderingContext2D.prototype.strokeRect;CanvasRenderingContext2D.prototype.strokeRect=function(...args){
   (this.canvas.__riskBoxes??=[]).push(args);const result=stroke.apply(this,args);
   // Read the real rendered border immediately, before the next video-frame
   // clearRect can erase it. This observes pixels; it never paints a fixture box.
   const transform=this.getTransform(),x=Math.round((args[0]+args[2]/2)*transform.a+transform.e),y=Math.round(args[1]*transform.d+transform.f);
   if(x>0&&y>0&&x<this.canvas.width-1&&y<this.canvas.height-1){const p=this.getImageData(x-1,y-1,3,3).data;for(let i=0;i<p.length;i+=4)if(p[i]>180&&p[i+1]<170&&p[i+2]<120&&p[i+3]>0){window.__riskPixelPaints++;break;}}
   return result;
  };
  const Socket=window.WebSocket;window.WebSocket=class extends Socket{send(data){if(typeof data==='string'){for(const part of data.split('\x1e'))try{const x=JSON.parse(part);if(x.target)window.__invocations.push(x.target);}catch{}}return super.send(data);}};
 },{role,identity:identities[role],noSpeech});
 const page=await context.newPage();page.setDefaultTimeout(20000);page.on('pageerror',e=>errors.push(e.message));
 await page.goto(new URL(role==='ADMIN'||role==='LIFEGUARD'?'/admin/safety/activate-alerts':'/',server.resolvedUrls.local[0]).href);await connected(page);if(noSpeech)assert.equal(await page.evaluate(()=>typeof window.speechSynthesis),'undefined');return page;
}
async function openVideo(page){await popup(page).getByRole('button',{name:'Xem chi tiết',exact:true}).click();await dialog(page).locator('video').waitFor();await page.waitForFunction(()=>[...document.querySelectorAll('video')].some(v=>v.readyState>=2&&v.videoWidth>0));}
async function closeDialog(page){await dialog(page).waitFor({state:'hidden'});}
async function hasRiskPixels(page){return dialog(page).locator('canvas').evaluateAll(canvases=>canvases.some(c=>{const data=c.getContext('2d')?.getImageData(0,0,c.width,c.height).data;if(!data)return false;for(let i=0;i<data.length;i+=4)if(data[i]>180&&data[i+1]<170&&data[i+2]<120&&data[i+3]>0)return true;return false;}));}
async function presentOverlay(page){const before=await page.evaluate(()=>window.__riskPixelPaints),deadline=Date.now()+8000,trace=[];while(Date.now()<deadline){const response=await api('/test/edge/overlay/present');assert.equal(response.status,200);trace.push({server:response.data,videoRtp:await page.evaluate(()=>window.__latestVideoRtp)});if(await page.evaluate(()=>window.__riskPixelPaints)>before)return;await wait(60);}await fs.writeFile(path.join(output,'overlay-rtp-trace.json'),JSON.stringify(trace,null,2));await fs.writeFile(path.join(output,'overlay-browser-diagnostics.json'),JSON.stringify(await page.evaluate(()=>window.__cameraDiagnostics?.get()),null,2));assert.fail('Fresh RTP-matched metadata did not paint a risk box');}
try{
 if(listActionsOnly){
 guard=await newPage('LIFEGUARD');
 await guard.goto(new URL('/admin/safety/alerts',server.resolvedUrls.local[0]).href);await connected(guard);
 const row=alert=>guard.locator(`.safety-alert-table tr[data-row-key="${alert.id}"]`);
 const buttons=alert=>row(alert).getByRole('button',{name:/^(Xác nhận|Hủy)$/});
 const first=await risk('list-dismissed','CRITICAL');await popup(guard).waitFor();await api('/test/edge/camera/present');
 await row(first).getByRole('button',{name:'Xác nhận',exact:true}).waitFor();
 const releasedBefore=await guard.evaluate(()=>window.__invocations.filter(x=>x==='UnsubscribeCameraAnalysis').length);
 // The popup is dismissed by opening details. Closing that modal is a local
 // dismissal and must leave the list's independent camera subscription alive.
 await popup(guard).getByRole('button',{name:'Xem chi tiết',exact:true}).click();
 await dialog(guard).getByRole('button',{name:'Đóng',exact:true}).click();
 await closeDialog(guard);await popup(guard).waitFor({state:'detached'});
 assert.equal(await buttons(first).count(),2);
 assert.equal(await guard.evaluate(()=>window.__invocations.filter(x=>x==='UnsubscribeCameraAnalysis').length),releasedBefore);
 const start=Date.now();while(Date.now()-start<11000){await api('/test/edge/camera/present');await wait(400);}
 assert.equal(await buttons(first).count(),2);assert.equal(await popup(guard).count(),0);
 assert.equal((await api(`/api/alerts/${first.id}`,'GET')).data.status,'PENDING');
 checks.push('List: opening and closing details dismisses popup without releasing list subscription or mutating PENDING; its own live episode retains ACK/CANCEL past 10s');
 // Real HTTP analysis polling must detect recovery even when Hub is unavailable.
 await guard.route('**/hubs/notifications/**',route=>route.abort());
 await guard.evaluate(async()=>{const m=await import('/src/services/signalrClient.js');await m.getSignalRConnection().stop();});
 await api('/test/edge/camera/cleared');await row(first).getByRole('button',{name:'Xác nhận',exact:true}).waitFor({state:'detached'});
 assert.equal(await buttons(first).count(),0);assert.equal(await row(first).getByRole('button',{name:'Xem chi tiết',exact:true}).count(),1);
 await automaticallyCancelled(first);
 await row(first).getByRole('button',{name:'Xem chi tiết',exact:true}).click();await guard.getByRole('dialog').filter({hasText:'Ảnh chụp camera'}).waitFor();
 await guard.getByRole('dialog').filter({hasText:'Ảnh chụp camera'}).getByRole('button',{name:'Close',exact:true}).click();
 await guard.unroute('**/hubs/notifications/**');await guard.evaluate(async()=>{const m=await import('/src/services/signalrClient.js');await m.startSignalRConnection();});await connected(guard);
 checks.push('List: real HTTP polling removes actions on recovery while Hub is unavailable; automatically CANCELLED row remains view-only and its snapshot opens');
 const reused=await risk('list-new-episode','CRITICAL');await api('/test/edge/camera/present');
 await row(reused).getByRole('button',{name:'Xác nhận',exact:true}).waitFor();assert.equal(await buttons(first).count(),0);
 await api('/test/edge/camera/new-episode');await row(reused).getByRole('button',{name:'Xác nhận',exact:true}).waitFor({state:'detached'});
 await automaticallyCancelled(reused);
 const other=await risk('list-other-track','CRITICAL');await api('/test/edge/camera/present');
 await row(other).getByRole('button',{name:'Xác nhận',exact:true}).waitFor();
 await api('/test/edge/camera/other-track');await row(other).getByRole('button',{name:'Xác nhận',exact:true}).waitFor({state:'detached'});
 await automaticallyCancelled(other);
 const second=await risk('list-manual-cancel','CRITICAL');await api('/test/edge/camera/present');
 await row(second).getByRole('button',{name:'Hủy',exact:true}).waitFor();
 const cancelled=guard.waitForResponse(r=>r.request().method()==='PATCH'&&r.url().endsWith(`/api/alerts/${second.id}/cancel`));
 await row(second).getByRole('button',{name:'Hủy',exact:true}).click();assert.equal((await cancelled).status(),200);cancelIds.push(second.id);
 await row(second).getByRole('button',{name:'Hủy',exact:true}).waitFor({state:'detached'});
 assert.equal((await api(`/api/alerts/${second.id}`,'GET')).data.status,'CANCELLED');
 checks.push('List: track reuse/new episode and another active track cannot revive an old warning; CANCEL updates the real DB and removes actions');
 const third=await risk('list-acknowledged','CRITICAL');await api('/test/edge/camera/present');
 const acknowledged=guard.waitForResponse(r=>r.request().method()==='PATCH'&&r.url().endsWith(`/api/alerts/${third.id}/acknowledge`));
 await row(third).getByRole('button',{name:'Xác nhận',exact:true}).click();assert.equal((await acknowledged).status(),200);ackIds.push(third.id);
 await row(third).getByRole('button',{name:'Xác nhận',exact:true}).waitFor({state:'detached'});
 assert.equal((await api(`/api/alerts/${third.id}`,'GET')).data.status,'ACKNOWLEDGED');
 checks.push('List: ACK persists one rescue incident and removes actions through shared HTTP/Hub reconciliation');
 }else if(overlayOnly){
 guard=await newPage('LIFEGUARD');
 const overlay=await risk('overlay-boundaries');await popup(guard).waitFor();await openVideo(guard);
 assert.equal(await hasRiskPixels(guard),false);await presentOverlay(guard);
 await api('/test/edge/overlay/stale');await wait(1300);assert.equal(await hasRiskPixels(guard),false);
 for(let i=0;i<3;i++){await api('/test/edge/overlay/wrong-rtp');await wait(50);}assert.equal(await hasRiskPixels(guard),false);
 // A deliberately far-ahead RTP observation cannot be followed by a lower
 // clock in the same session. Start a fresh session before restoring real RTP.
 await api('/test/edge/overlay/reset');await wait(250);assert.equal(await hasRiskPixels(guard),false);
 await presentOverlay(guard);await api('/test/edge/overlay/reset');await wait(250);assert.equal(await hasRiskPixels(guard),false);
 await dialog(guard).getByRole('button',{name:'Hủy',exact:true}).click();cancelIds.push(overlay.id);await closeDialog(guard);
 checks.push('UI-04: actual video/RTP match paints a controlled risk; stale metadata, unmatched RTP and new empty tracking session remove boxes; pending DB row alone paints none');
 }else{
 const admin=await newPage('ADMIN');guard=await newPage('LIFEGUARD');
 if(scenario==="full"||scenario==="roles"){
 const customer=await newPage('CUSTOMER'),sales=await newPage('SALES');
 const initial=await risk('role-matrix');
 await popup(admin).waitFor();await popup(guard).waitFor();await wait(400);
 assert.equal(await popup(customer).count(),0);assert.equal(await popup(sales).count(),0);
 checks.push('UI-01: real initial ADMIN/LIFEGUARD recipients; CUSTOMER/SALES have no popup');await cancel(initial);await customer.context().close();await sales.context().close();await guard.bringToFront();
 await popup(guard).waitFor({state:'detached'});
 }
 if(scenario==="full"||scenario==="stale-http"){
 // Delay an actual HTTP response without replacing its JSON; SignalR escalation must win.
 const stale=await risk('stale-http');let release,heldResolve;const held=new Promise(r=>heldResolve=r),gate=new Promise(r=>release=r);let delayed=false;
 await guard.route('**/api/alerts?**',async route=>{if(delayed)return route.continue();delayed=true;const response=await route.fetch();heldResolve();await gate;await route.fulfill({response});});
 await guard.reload({waitUntil:'domcontentloaded'});await held;await connected(guard);const escalated=await risk('stale-http','CRITICAL');assert.equal(stale.id,escalated.id);
 await popup(guard).getByText('Khẩn cấp',{exact:true}).waitFor();release();await wait(400);assert.equal(await popup(guard).getByText('Chú ý',{exact:true}).count(),0);await guard.unroute('**/api/alerts?**');
 checks.push('UI-01: delayed real WARNING list response cannot replace CRITICAL Hub escalation');await cancel(escalated);await popup(guard).waitFor({state:'detached'});
 }
 if(scenario==="full"||scenario==="expiry"){
 const timed=await risk('timer-renew');await popup(guard).waitFor();
 // Renew the corresponding track/episode. An unrelated track must not extend this popup.
 const start=Date.now();while(Date.now()-start<11000){await api('/test/edge/camera/present');await wait(400);}
 assert.equal(await popup(guard).count(),1);await api('/test/edge/camera/other');await api('/test/edge/camera/offline');await wait(250);assert.equal(await popup(guard).count(),1);
 await guard.waitForTimeout(8500);assert.equal(await popup(guard).count(),1);await popup(guard).waitFor({state:'detached',timeout:4000});
 await automaticallyCancelled(timed);checks.push('UI-02: matching risk retains popup past 10s; offline evidence expires the persisted alert after the 10s fallback without a human handler');
 }
 if(scenario==="full"||scenario==="co-view"){
 const old=await risk('old-modal','CRITICAL');
 // Keep the declared live camera current while the modal connects. A single
 // startup observation can expire before a second viewer mounts. These
 // controlled updates have no RTP match, so they must still paint no box.
 const renewal=setInterval(()=>void api('/test/edge/camera/present').catch(()=>{}),400);
 try{
 await api('/test/edge/camera/present');
 await popup(guard).waitFor();await popup(admin).waitFor();
 // The alert card is shared through the operator group: opening one client's
 // modal must not remove the other client's card or create a duplicate alert.
 assert.equal(await popup(admin).count(),1);
 await openVideo(guard);
 await dialog(guard).getByText('AI đang giám sát',{exact:true}).waitFor();
 assert.equal(await popup(admin).count(),1);
 // Pending Warning geometry must not be reconstructed as a live overlay with no AI observations.
 // Smooth playback paints the blue source video into the canvas too; opaque
 // video pixels are expected. Detect the red/orange risk colours, not alpha.
 const pixels=await dialog(guard).locator('canvas').evaluateAll(canvases=>canvases.map(c=>{const ctx=c.getContext('2d');if(!ctx)return false;const data=ctx.getImageData(0,0,c.width,c.height).data;for(let i=0;i<data.length;i+=4)if(data[i]>180&&data[i+1]<170&&data[i+2]<120&&data[i+3]>0)return true;return false;}));assert.ok(pixels.length>0&&pixels.every(x=>!x));
 await guard.waitForTimeout(11000);assert.equal(await popup(admin).count(),1);
 await dialog(guard).getByRole('button',{name:'Hủy',exact:true}).click();cancelIds.push(old.id);
 await popup(admin).waitFor({state:'detached'});await closeDialog(guard);
 checks.push('UI-03/UI-04: actual WebRTC video; pending Warning does not reconstruct overlay; operator card remains shared while another client views the modal');
 }finally{clearInterval(renewal);}
 }
 if(scenario==="full"||scenario==="speech"){
 const ack=await risk('speech-once','CRITICAL');await popup(guard).waitFor();await openVideo(guard);await dialog(guard).getByRole('button',{name:'Xác nhận',exact:true}).click();ackIds.push(ack.id);
 await guard.waitForFunction(()=>window.__spoken.length===1);await closeDialog(guard);await popup(admin).waitFor({state:'detached'});
 await guard.reload();await connected(guard);await api(`/test/edge/rebroadcast/${ack.id}/incident_created`);await api(`/test/edge/image/${ack.id}`);await wait(500);assert.equal(await guard.evaluate(()=>window.__spoken.length),0);
 checks.push('UI-06: one speech for ACK HTTP/Hub echo; persisted sessionStorage suppresses repeat after remount and image update');
 }
 if(scenario==="full"||scenario==="no-speech"){
 const noSpeech=await newPage('LIFEGUARD',{noSpeech:true});const silent=await risk('no-speech','CRITICAL');await popup(noSpeech).waitFor();await popup(noSpeech).getByRole('button',{name:'Xác nhận',exact:true}).click();ackIds.push(silent.id);await popup(noSpeech).waitFor({state:'detached'});assert.equal((await api(`/api/alerts/${silent.id}`,'GET')).data.status,'ACKNOWLEDGED');await noSpeech.context().close();
 checks.push('UI-06: absent speech API does not block real acknowledgement or DB commit');
 }
 if(scenario==="full"||scenario==="reconnect"){
 await guard.route('**/hubs/notifications/**',route=>route.abort());
 await guard.evaluate(async()=>{const m=await import('/src/services/signalrClient.js');await m.getSignalRConnection().stop();});
 // Create the missed alert at the real polling request boundary. A fresh test
 // starts its 15s poll interval from zero; inserting immediately would make the
 // alert older than the 10s popup admission window. Forward the genuine request
 // unchanged after the real backend write; no HTTP response is fabricated.
 let injected=false;
 await guard.route('**/api/alerts?**',async route=>{
  if(injected)return route.continue();
  injected=true;
  await risk('reconnect');assert.equal(await popup(guard).count(),0);
  await route.continue();
 });
 await popup(guard).waitFor({timeout:20000}); // Real 15s HTTP polling while Hub reconnect is unavailable.
 await guard.unroute('**/api/alerts?**');
 await guard.unroute('**/hubs/notifications/**');await guard.evaluate(async()=>{const m=await import('/src/services/signalrClient.js');await m.startSignalRConnection();});await connected(guard);
 const current=await risk('reconnect','CRITICAL');
 const conflict=await guard.evaluate(async id=>{const {monitoringService}=await import('/src/features/safety/services/monitoringService.js');try{await monitoringService.handleAlert(id,'acknowledge','WARNING');return 0;}catch(e){return e.response.status;}},current.id);assert.equal(conflict,409);await popup(guard).getByText('Khẩn cấp',{exact:true}).waitFor();await cancel(current);await popup(guard).waitFor({state:'detached'});
 checks.push('RT-02: real HTTP polling recovers missed alert while Hub negotiation is unavailable; reconnect resubscribes and stale action 409 reconciles severity');
 }
 if(scenario==="full"||scenario==="logout"){
 // Native view cleanup on logout and positive re-subscription on login.
 const logout=await risk('logout-video');await popup(guard).waitFor();await openVideo(guard);
 const oldConnectionId=await guard.evaluate(async()=>{const m=await import('/src/services/signalrClient.js');return m.getSignalRConnection().connectionId;});
 const deletion=guard.waitForResponse(r=>r.request().method()==='DELETE'&&r.url().includes('/camera/views/'));
 await guard.evaluate(async()=>{const {useAuthStore}=await import('/src/features/auth/store/authStore.js');useAuthStore.getState().setSession(null);});assert.equal((await deletion).status(),204);
 await guard.waitForFunction(()=>window.__peers.every(p=>p.connectionState==='closed'));assert.equal(await popup(guard).count(),0);await api('/test/edge/camera/present');await wait(300);assert.equal(await popup(guard).count(),0);
 await guard.waitForFunction(async()=>{const m=await import('/src/services/signalrClient.js');return m.getSignalRConnection().state==='Disconnected';});
 await guard.evaluate(async identity=>{const {useAuthStore}=await import('/src/features/auth/store/authStore.js');useAuthStore.getState().setSession({id:identity.id,role:'LIFEGUARD',roles:['LIFEGUARD'],username:'Restored guard',accessToken:identity.token,expiresAtUtc:new Date(Date.now()+300000).toISOString()});},identities.LIFEGUARD);
 await guard.goto(new URL('/admin/safety/activate-alerts',server.resolvedUrls.local[0]).href);await connected(guard);await popup(guard).waitFor();
 assert.notEqual(await guard.evaluate(async()=>{const m=await import('/src/services/signalrClient.js');return m.getSignalRConnection().connectionId;}),oldConnectionId);
 await guard.waitForFunction(()=>window.__invocations.includes('SubscribeCameraAnalysis'));await cancel(logout);await popup(guard).waitFor({state:'detached'});
 checks.push('UI-05: logout closes native view by DELETE, closes peers/removes popup; login resubscribes and resyncs pending state');
 }
 if(scenario==="full"||scenario==="manual-timeout"){
 // Local echo must not restart physical audio; the real 30-second timer is unchanged.
 const plays=await guard.evaluate(()=>window.__plays);await guard.getByRole('button',{name:'KÍCH HOẠT NGAY',exact:false}).click();const response=guard.waitForResponse(r=>r.url().endsWith('/api/safety-alerts/activate')&&r.request().method()==='POST');
 await guard.getByRole('button',{name:'XÁC NHẬN KÍCH HOẠT',exact:true}).click();assert.equal((await response).status(),200);await guard.locator('.alert-active-overlay').waitFor();await wait(500);assert.equal(await guard.evaluate(()=>window.__plays)-plays,1);
 await guard.waitForTimeout(27500);assert.equal(await guard.locator('.alert-active-overlay').count(),1);await guard.locator('.alert-active-overlay').waitFor({state:'detached',timeout:4500});
 checks.push('MAN-04: real HTTP/Hub echo starts audio once and the 30-second timer clears the overlay');
 }
 if(scenario==="full"||scenario==="manual-network"){
 await guard.context().setOffline(true);await guard.getByRole('button',{name:'KÍCH HOẠT NGAY',exact:false}).click();await guard.getByRole('button',{name:'XÁC NHẬN KÍCH HOẠT',exact:true}).click();await guard.locator('.alert-active-overlay').waitFor();await guard.getByText('Cảnh báo khẩn cấp đang phát tại máy này (chưa thể lưu lên máy chủ).',{exact:false}).waitFor();await guard.locator('.alert-stop-btn').click();assert.equal(await guard.locator('.alert-active-overlay').count(),0);await guard.context().setOffline(false);
 checks.push('MAN-04: network outage keeps a local alarm, reports unsaved state and Stop works'); }

 }
 assert.deepEqual(errors,[]);await guard.screenshot({path:path.join(output,'edge-success.png'),fullPage:true});
 await fs.writeFile(path.join(output,'checks.json'),JSON.stringify({passed:true,checks,cancelIds,ackIds,errors,controls:['Real API, DB, Hub and native RTSP/WebRTC','Risk decisions/camera-risk metadata injected only by authorized test-host routes','Delayed real list response, browser transport offline and stubbed speech/audio','Native AI inference is disabled in this browser case']},null,2));console.log(JSON.stringify({passed:true,checks}));
}catch(error){if(guard)await guard.screenshot({path:path.join(output,'edge-failure.png'),fullPage:true}).catch(()=>{});await fs.writeFile(path.join(output,'checks.json'),JSON.stringify({passed:false,checks,cancelIds,ackIds,errors,failure:error.message},null,2));throw error;}
finally{await browser.close();await server.close();}
