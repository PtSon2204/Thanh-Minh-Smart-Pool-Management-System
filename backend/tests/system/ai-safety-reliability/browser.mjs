import fs from 'node:fs/promises';
import path from 'node:path';
import assert from 'node:assert/strict';
import {pathToFileURL} from 'node:url';
let raw='';for await(const b of process.stdin)raw+=b;
const cfg=JSON.parse(raw),{root,apiBase,token,userId,output,cameraId}=cfg;
process.env.VITE_API_BASE_URL=apiBase;process.env.VITE_SIGNALR_HUB_URL=apiBase;
const frontend=path.join(root,'frontend/thanh-minh-smart-pool');
const {createServer}=await import(pathToFileURL(path.join(frontend,'node_modules/vite/dist/node/index.js')));
const {chromium}=await import(pathToFileURL(path.join(root,'backend/.test-runtime/ui-test/node_modules/playwright-core/index.mjs')));
const server=await createServer({root:frontend,mode:'camera-test',logLevel:'error',server:{host:'127.0.0.1',port:0}});await server.listen();
const browser=await chromium.launch({channel:'chrome',headless:true});let page;const evidence=[];
const save=async(n,v)=>fs.writeFile(path.join(output,n),JSON.stringify(v,null,2));
async function stage(value){const until=Date.now()+90000;while(Date.now()<until){try{if(JSON.parse(await fs.readFile(path.join(output,'browser-stage.json'),'utf8')).stage===value)return;}catch{}await new Promise(r=>setTimeout(r,100));}throw Error('Stage watchdog: '+value);}
try{
 const context=await browser.newContext({viewport:{width:1440,height:1000}});
 await context.addInitScript(({token,userId})=>sessionStorage.setItem('thanh-minh-auth-session',JSON.stringify({state:{session:{id:userId,role:'ADMIN',roles:['ADMIN'],username:'AI safety test operator',accessToken:token,expiresAtUtc:new Date(Date.now()+600000).toISOString()}},version:0})),{token,userId});
 page=await context.newPage();await page.goto(new URL('/admin/safety/list-camera',server.resolvedUrls.local[0]).href);
 if(cfg.mode==='tracking'){
  // A hidden image-gated popup can contain the same name. Readiness here is
  // specifically the camera card, not the independent alert popup.
  await page.locator('.camera-card-title').getByText('Camera A',{exact:true}).waitFor({timeout:30000});
  await save('browser-ready.json',{utc:new Date().toISOString()});await stage('missing');
  const analysis=await fetch(`${apiBase}/api/cameras/${cameraId}/analysis`,{headers:{Authorization:`Bearer ${token}`}}).then(r=>r.json());
  assert(analysis.activeRiskTrackIds.includes('aisr-person'));assert.equal(analysis.risks.length,0);
  const text=await page.locator('body').innerText();assert(!text.includes('Đã xác nhận đuối nước'));assert(!text.includes('Đã xác nhận an toàn'));
  await page.screenshot({path:path.join(output,'tracking-missing.png'),fullPage:true});await save('browser-missing.json',{utc:new Date().toISOString(),analysis,text});
  let current;const until=Date.now()+30000;while(Date.now()<until){try{current=JSON.parse(await fs.readFile(path.join(output,'browser-stage.json'),'utf8')).stage;if(current==='finish'||current==='recovered')break;}catch{}await new Promise(r=>setTimeout(r,100));}
  assert(['finish','recovered'].includes(current));
  if(current==='recovered'){const next=await fetch(`${apiBase}/api/cameras/${cameraId}/analysis`,{headers:{Authorization:`Bearer ${token}`}}).then(r=>r.json());assert.equal(next.activeRiskTrackIds.length,0);await save('valid-recovery.json',{utc:new Date().toISOString(),next});}
  await save('tracking-browser.json',{passed:true,scope:'Real browser/API/SignalR; controlled decoded observations; no RTSP pixels or model accuracy claims',state:current});
 }else{
 await page.getByText('Camera AI đang giám sát',{exact:true}).first().waitFor({timeout:45000});
 await page.screenshot({path:path.join(output,'fresh-analysis.png'),fullPage:true});
 await save('browser-ready.json',{utc:new Date().toISOString()});
 await stage('stale');
 await page.getByText('Camera AI đang chờ dữ liệu',{exact:true}).first().waitFor({timeout:20000});
 const status=await fetch(`${apiBase}/api/cameras/${cameraId}/analysis`,{headers:{Authorization:`Bearer ${token}`}}).then(r=>r.json());
 assert.notEqual(status.state,'Connected');assert.equal(status.frameId,null);
 evidence.push({stage:'stale',utc:new Date().toISOString(),status,text:await page.locator('body').innerText()});
 await page.screenshot({path:path.join(output,'stale-analysis.png'),fullPage:true});await save('browser-stale.json',{utc:new Date().toISOString()});
 await stage('offline');
 await page.getByText('Camera AI đang chờ dữ liệu',{exact:true}).first().waitFor({timeout:20000});
 const offline=await fetch(`${apiBase}/api/cameras/${cameraId}/analysis`,{headers:{Authorization:`Bearer ${token}`}}).then(r=>r.json());assert.equal(offline.state,'CameraOffline');assert.equal(offline.frameId,null);
 evidence.push({stage:'offline',utc:new Date().toISOString(),status:offline,text:await page.locator('body').innerText()});
 await page.screenshot({path:path.join(output,'offline-analysis.png'),fullPage:true});
 await save('freshness-browser.json',{passed:true,evidence,scope:'Actual frontend, API and SignalR; decoded frames injected before real V7 inference. WebRTC/RTSP pixels not exercised by this adapter.'});
 }
}catch(e){if(page)await page.screenshot({path:path.join(output,'freshness-browser-failure.png'),fullPage:true}).catch(()=>{});throw e;}
finally{await browser.close();await server.close();}
