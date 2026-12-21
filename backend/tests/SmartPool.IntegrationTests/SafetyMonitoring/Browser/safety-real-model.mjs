// No injected detections, risk decisions, snapshot responses or alert records.
// Fixture manifest and operator-published loopback source must identify the same labelled clip interval.
import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { assertSnapshotMatches } from './snapshot-assertions.mjs';
let input='';for await(const chunk of process.stdin)input+=chunk;
const {root,apiBase,token,userId,output,fixture}=JSON.parse(input);
process.env.VITE_API_BASE_URL=apiBase;process.env.VITE_SIGNALR_HUB_URL=apiBase;
const frontend=path.join(root,'frontend/thanh-minh-smart-pool');
const {createServer}=await import(pathToFileURL(path.join(frontend,'node_modules/vite/dist/node/index.js')));
const {chromium}=await import(pathToFileURL(process.env.SMARTPOOL_PLAYWRIGHT_MODULE||path.join(root,'backend/.test-runtime/ui-test/node_modules/playwright-core/index.mjs')));
const server=await createServer({root:frontend,mode:'camera-test',logLevel:'error',server:{host:'127.0.0.1',port:0}});await server.listen();
const browser=await chromium.launch({channel:'chrome',headless:true});
const samples=[],errors=[];let page;
try{
  const context=await browser.newContext();
  await context.addInitScript(({token,userId})=>sessionStorage.setItem('thanh-minh-auth-session',JSON.stringify({state:{session:{id:userId,role:'ADMIN',roles:['ADMIN'],username:'Labelled model operator',accessToken:token,expiresAtUtc:new Date(Date.now()+600000).toISOString()}},version:0})),{token,userId});
  page=await context.newPage();page.setDefaultTimeout(20000);page.on('pageerror',error=>errors.push(error.message));
  await page.goto(new URL('/admin/safety/list-camera',server.resolvedUrls.local[0]).href);
  await page.evaluate(async()=>{
    const {getSignalRConnection}=await import('/src/services/signalrClient.js');const hub=getSignalRConnection();
    window.__modelEvents=[];
    for(const event of ['alert_created','alert_escalated','alert_updated'])hub.on(event,data=>window.__modelEvents.push({event,data}));
  });
  await page.waitForFunction(async()=>(await import('/src/services/signalrClient.js')).getSignalRConnection().state==='Connected');
  const headers={Authorization:`Bearer ${token}`,'Content-Type':'application/json'};
  const created=await fetch(apiBase+'/api/equipments',{method:'POST',headers,body:JSON.stringify({name:'Labelled Model Camera',category:'Camera',location:'Labelled Fixture Pool',cameraConnection:{protocol:'RTSP',streamUrl:fixture.rtspUrl}})});
  assert.equal(created.status,201);const {id}=await created.json();
  const deadline=Date.now()+fixture.testDurationSeconds*1000;
  const frames=new Set(),tracks=new Set();let warningSeen=false;
  while(Date.now()<deadline){
    const response=await fetch(`${apiBase}/api/cameras/${id}/analysis`,{headers});assert.equal(response.status,200);
    const metadata=await response.json();
    if(metadata.state==='Connected'&&metadata.frameId){
      assert.equal(metadata.cameraId,id);frames.add(metadata.frameId);
      for(const detection of metadata.detections||[]){tracks.add(detection.trackId);assert.equal(detection.box.length,4);assert.ok(detection.box.every(x=>x>=0&&x<=1));}
      if(fixture.label==='NORMAL'){
        // Snapshot upload failure must not mask a false risk decision.
        assert.equal((metadata.risks||[]).length,0,'False risk decision during the labelled normal interval');
        assert.equal((metadata.displayRisks||[]).length,0,'False displayed danger during the labelled normal interval');
        assert.equal((metadata.activeRiskTrackIds||[]).length,0,'False latched danger during the labelled normal interval');
      }
      samples.push(metadata);
    }
    if(fixture.label==='DROWNING'&&!warningSeen){
      const popup=page.getByRole('alertdialog',{name:'Cảnh báo an toàn'});
      if(await popup.getByText('Chú ý',{exact:true}).isVisible()){
        warningSeen=true;await page.screenshot({path:path.join(output,'warning-popup.png')});
      }
    }
    await new Promise(resolve=>setTimeout(resolve,100)); // Sampling cadence only; assertions use observed outcomes.
  }
  assert.ok(frames.size>=3,'No sustained real inference observations');assert.ok(tracks.size>0,'No real swimmer tracking observed');
  const alertsResponse=await fetch(apiBase+'/api/alerts',{headers});assert.equal(alertsResponse.status,200);
  const alerts=(await alertsResponse.json()).items;
  if(fixture.label==='NORMAL')assert.equal(alerts.length,0,'False danger alert during the labelled normal interval');
  else{
    assert.equal(warningSeen,true,'Required WARNING popup did not occur');
    const popup=page.getByRole('alertdialog',{name:'Cảnh báo an toàn'});
    await popup.getByText('Khẩn cấp',{exact:true}).waitFor();
    assert.equal(alerts.length,1,'Same episode must not create duplicate alerts');
    assert.equal(alerts[0].cameraId,id);assert.equal(alerts[0].severity,'CRITICAL');
    const events=await page.evaluate(()=>window.__modelEvents);
    const warning=events.find(e=>e.event==='alert_created'&&e.data.severity==='WARNING');
    const critical=events.find(e=>e.event==='alert_escalated'&&e.data.severity==='CRITICAL');
    assert.ok(warning,'Required WARNING creation event absent');assert.ok(critical,'Required CRITICAL escalation event absent');
    assert.equal(warning.data.id,critical.data.id);assert.equal(critical.data.id,alerts[0].id);
    await popup.getByRole('button',{name:'Xem chi tiết',exact:true}).click();
    const details=page.getByRole('dialog').filter({hasText:'Camera LIVE'});
    await details.getByText('Labelled Model Camera',{exact:true}).first().waitFor();
    const video=details.locator('video');await video.waitFor();
    await video.evaluate(element=>new Promise((resolve,reject)=>{
      if(element.videoWidth>0&&element.currentTime>0)return resolve();
      const timeout=setTimeout(()=>reject(new Error('Selected live video did not resume')),20000);
      element.addEventListener('timeupdate',()=>{if(element.videoWidth>0&&element.currentTime>0){clearTimeout(timeout);resolve();}},{once:true});
    }));
    await details.getByText('Ảnh tại thời điểm phát hiện',{exact:true}).click();
    const image=details.getByRole('img',{name:'Ảnh camera tại thời điểm cảnh báo',exact:true});
    await assertSnapshotMatches(image,alerts[0].imageUrl,apiBase,token);
    assert.ok(await image.evaluate(img=>img.naturalWidth>0&&img.naturalHeight>0));
    await page.screenshot({path:path.join(output,'critical-details.png')});
  }
  assert.deepEqual(errors,[]);
  await fs.writeFile(path.join(output,'observations.json'),JSON.stringify({fixture,cameraId:id,frames:frames.size,tracks:tracks.size,warningSeen,samples,alerts,errors},null,2));
}catch(error){if(page)await page.screenshot({path:path.join(output,'failure.png')}).catch(()=>{});throw error;}
finally{await browser.close();await server.close();}
