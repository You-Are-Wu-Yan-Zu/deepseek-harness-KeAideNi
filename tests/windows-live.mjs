import {createRequire} from 'node:module'
import {pathToFileURL} from 'node:url'
import {resolve,join,dirname,basename,isAbsolute} from 'node:path'
import {randomBytes} from 'node:crypto'
import {spawn,spawnSync} from 'node:child_process'
import {createInterface} from 'node:readline'
import {tmpdir} from 'node:os'
import {mkdtempSync, realpathSync, rmSync, mkdirSync, appendFileSync,existsSync,readFileSync,unlinkSync} from 'node:fs'
import {setTimeout as delay} from 'node:timers/promises'
import {applyLiveCheck,displayName} from '../index.js'
import assert from 'node:assert/strict'

const registryOnly=process.argv.includes('--registry-only')
const root=resolve(import.meta.dirname,'..')
const out=resolve(root,`../${displayName}-reports`)
const executable=join(root,'app',`${displayName}.exe`)
mkdirSync(out,{recursive:true})
const report=join(out,'windows-'+new Date().toISOString().replaceAll(':','-')+'.jsonl')
const log=(event,data={})=>{
  const r=JSON.stringify({time:new Date().toISOString(),event,...data})
  appendFileSync(report,r+'\n'); console.log(r)
}
const health=()=>{
  const p=spawnSync(executable,['--health'],{encoding:'utf8',timeout:12000})
  if(p.status!==0) throw Error(`无法运行「${displayName}」，请检查 .NET 8 Desktop Runtime。`)
  return JSON.parse(p.stdout.replace(/^\uFEFF/,''))
}
const temp=realpathSync(tmpdir())
let ctx, dir, ask, stage='preflight', seen=0
const read=async()=>{
  const s=await ask('status')
  if(s.state==='closed'||!s.live) throw Error('窗口已关闭，未获得本次真实连接。')
  for(const m of s.live.milestones.slice(seen)){log('windows',m); seen++}
  if(s.live.failed) throw Error(s.live.detail)
  return s
}
async function waitFor(state,seconds){
  const until=Date.now()+seconds*1000
  while(Date.now()<until){
    const v=await read()
    if(v.state===state) return v
    await delay(500)
  }
  throw Error('等待操作超时：'+state)
}
try{
  console.log('本地联调记录：'+report)
  const pre=health();log('preflight',pre)
  if(!registryOnly && !pre.defaultDesktop) throw Error('请在本机 Windows 主桌面运行此测试。')
  if(!registryOnly && pre.session>0 && pre.console>0 && pre.session!==pre.console){
    stage='child'
    const side=spawn(executable,['--live-share'],{stdio:['pipe','pipe','inherit']})
    const code=new Promise((res,rej)=>{side.once('error',rej);side.once('exit',res)})
    const lines=createInterface({input:side.stdout,crlfDelay:Infinity})
    for await (const line of lines) log('child',JSON.parse(line.replace(/^\uFEFF/,'')))
    if(await code!==0) throw Error('子桌面启动失败。')
    log('childClosed')
  } else {
  if(pre.session!==pre.console || pre.console<1) throw Error('未找到交互会话。')
  if(!registryOnly && pre.childQueryError) throw Error('无法确认现有子会话，Windows 错误 '+pre.childQueryError)
  stage='harness'
  const req=createRequire(resolve(process.argv.slice(2).find(x=>!x.startsWith('--'))??'D:/deepseek harness','resources/app/dsh/package.json'))
  const lib=id=>import(pathToFileURL(req.resolve('@deepseek-ai/'+id)))
  const {Context}=await lib('cordis')
  const {ToolsService}=await lib('dsh-tools')
  const Native=await lib('dsh-tool-registry-native')
  const {LocalAttachmentStore}=await lib('dsh-attachment-local')
  dir=mkdtempSync(join(temp,'aivd-live-'))
  ctx=new Context()
  const {SystemPrompt}=await lib('dsh-system-prompt')
  const sections=new Map()
  ctx.provide('systemPrompt',{tools:()=>()=>{},getSectionOrder:SystemPrompt.prototype.getSectionOrder,section:s=>{sections.set(s.name,s);return ()=>sections.delete(s.name)}})
  ctx.plugin(LocalAttachmentStore,{dshHome:dir});ctx.plugin(ToolsService);ctx.plugin(Native)
  const waitRegistry=async(required)=>{
    for(let i=0;i<100;i++){
      await delay(50)
      try{
        const entries=ctx.tools.getAll()
        if(!required || (entries.length===18 && ctx.tools.get('desk_status') && ctx.tools.get('desk_open'))) return
      }catch(e){if(!e.message.includes('tool registry is unavailable')) throw e}
    }
    throw Error('等待 Harness 工具注册超时。')
  }
  await waitRegistry(false)
  ctx.plugin({name:'aivd-live',inject:['tools','attachments'],apply:applyLiveCheck})
  await waitRegistry(true)
  const events=[]
  const message=(text,kind='user')=>events.push({type:'user/message',time:Date.now(),
    data:{source:{kind},role:'user',content:[{type:'text',text}]}})
  const agent={id:'WIN-LIVE',session:{snapshotEvents:()=>events}}
  ask=(op,args={})=>ctx.tools.get('desk_'+op).execute(args,{agent,signal:new AbortController().signal})
  assert.equal((await ask('status')).state,'closed')
  log('registryReady',{count:ctx.tools.getAll().length,registryOnly})
  if(!registryOnly){
  stage='connect'
  console.log(`请在 Windows 子桌面里双击「${displayName}」或同一份 app/${displayName}.exe，确认共享。`)
  console.log('可以移动鼠标。看到“点击已收到”后，先移动鼠标确认没有暂停，再单击测试框空白处接管。')
  message('继续') // Deliberately stale by the time the user takes over.
  await ask('open',{task:'测试专用窗口的中文输入、按键、桌面临时文件共用和鼠标接管。'})
  const ready=await waitFor('agent',480)
  const h=health()
  assert.ok(h.childActive&&h.child>0&&h.child!==h.console&&ready.source===`Windows  ·  子会话 ${h.child}`)
  log('verifiedChild',{session:h.child,console:h.console})
  assert.equal(ready.desktopFiles,'shared')
  const observe=async()=>{
    const r=await ask('observe')
    assert.ok(r.source===ready.source && r.app===displayName && r.target?.session===h.child)
    assert.ok(r.image.attachmentId && r.image.width===r.width && r.image.height===r.height)
    log('frame',{width:r.width,height:r.height,bytes:r.image.bytes,typed:r.target.typed,clicked:r.target.clicked})
    return r
  }
  stage='firstFrame'
  const first=await observe()
  assert.ok(!first.target.typed&&!first.target.clicked)
  const patch=await ask('zoom',{frame:first.frame,x:first.target.x-32,y:first.target.y-32,width:64,height:64})
  assert.equal(patch.image.width,64);assert.equal(patch.image.height,64)
  assert.equal(patch.frame,first.frame)
  log('cropVerified')
  stage='type'
  const typed=await ask('type',{frame:first.frame,text:'你好，子桌面'})
  assert.ok(typed.sent && typed.image && typed.frame!==first.frame && typed.target.typed)
  const home=await ask('key',{frame:typed.frame,key:'Home'})
  assert.equal(home.target.caret,0)
  const end=await ask('key',{frame:home.frame,key:'End'})
  assert.equal(end.target.caret,'你好，子桌面'.length)
  log('feedbackLoopVerified',{steps:end.step,visibleControls:first.controls.length})
  stage='desktopFile'
  const probe=spawnSync(executable,['--desktop-path'],{encoding:'utf8',timeout:12000})
  assert.equal(probe.status,0)
  const folder=probe.stdout.trim()
  assert.ok(isAbsolute(folder))
  const fileName=`desk-check-${randomBytes(8).toString('hex')}.txt`
  const location=join(folder,fileName), text='本机桌面文件联调'
  assert.ok(!existsSync(location))
  let created=false
  try {
    const saved=await ask('save_text',{frame:end.frame,fileName,text})
    created=saved.sent===true
    assert.equal(saved.createdFile,fileName)
    assert.equal(saved.desktopFiles,'shared')
    assert.equal(saved.desktopContentVerified,true)
    assert.equal(readFileSync(location,'utf8'),text)
    log('sharedFileVerified',{child:h.child,readFromConsole:h.console})
    await assert.rejects(ask('save_text',{frame:saved.frame,fileName,text}),/同名/)
    assert.equal(readFileSync(location,'utf8'),text)
    log('overwriteRejected')
  } finally {
    if(created && existsSync(location) && readFileSync(location,'utf8')===text){
      unlinkSync(location)
      log('testFileRemoved')
    }
  }
  await delay(550)
  let second=await observe()
  assert.ok(second.target.typed && !second.target.clicked && first.image.attachmentId!==second.image.attachmentId)
  log('chineseVerified')
  stage='stableTarget'
  let stable=0
  for(let i=0; i<6 && stable<2; i++){
    await delay(750)
    const fresh=await observe()
    assert.ok(fresh.target.typed && !fresh.target.clicked && fresh.target.region)
    stable=(fresh.target.x===second.target.x && fresh.target.y===second.target.y &&
      fresh.target.region===second.target.region)?stable+1:0
    second=fresh
  }
  if(stable<2) throw Error('确认按钮区域仍在变化，已停止，不发送点击。')
  log('targetStable')
  stage='click'
  const {x,y}=second.target
  const clicked=await ask('click',{frame:second.frame,x,y,button:'left'})
  assert.ok(clicked.sent && (clicked.target?.clicked || clicked.state==='paused'))
  log('clickFeedback',{steps:clicked.step,interrupted:!clicked.image})
  stage='takeover'
  console.log('请先移动鼠标，再单击测试框空白处，看到“已接管”后停下。')
  const paused=await waitFor('paused',240)
  assert.ok(paused.live.milestones.some(m=>m.eventName==='manualTakeover'))
  assert.ok(paused.live.milestones.some(m=>m.eventName==='input:mouseOrTouch'))
  await assert.rejects(ask('observe'),/共享|暂停|用户操作/)
  assert.equal((await ask('open',{task:'重复打开'})).state,'paused')
  assert.equal((await ask('resume')).state,'paused')
  message('继续','tool')
  assert.equal((await ask('resume')).state,'paused')
  message('暂时不要继续')
  assert.equal((await ask('resume')).state,'paused')
  log('takeoverVerified')
  stage='resume'
  await delay(1500)
  message('继续')
  assert.equal((await ask('resume')).state,'agent')
  log('resumeVerified',{source:'simulatedUserEvent'})
  await assert.rejects(ask('click',{frame:clicked.frame??second.frame,x,y,button:'left'}),/过期/)
  log('oldFrameRejected')
  const third=await observe()
  assert.ok(third.target.clicked && third.target.typed && second.image.attachmentId!==third.image.attachmentId)
  log('clickVerified')
  stage='pause'
  assert.equal((await ask('pause')).state,'paused')
  await assert.rejects(ask('observe'),/共享|暂停|用户操作/)
  log('pauseVerified')
  const done=await ask('finish')
  assert.equal(done.task,null)
  assert.equal(done.state,'human')
  await assert.rejects(ask('observe'),/共享|暂停|用户操作/)
  await assert.rejects(ask('open',{task:'重复任务'}),/等待用户/)
  await delay(75)
  message('检查同一窗口的下一项任务')
  const reused=await ask('open',{task:'检查同一窗口的下一项任务'})
  assert.equal(reused.state,'agent')
  assert.equal(reused.source,ready.source)
  assert.equal((await ask('finish')).state,'human')
  log('reusedSession',{source:'simulatedUserEvent'})
  log('finishedTask')
  stage='stop'
  assert.equal((await ask('stop')).state,'closed')
  await assert.rejects(ask('observe'),/desk_open/)
  log('stopVerified')
  let after
  for(let i=0;i<15;i++){
    await delay(650)
    after=health()
    if(after.childState==='Disconnected') break
  }
  assert.equal(after.child,h.child)
  assert.equal(after.childState,'Disconnected')
  log('finished',{after})
  console.log('真实子会话：输入、桌面文件共用、接管、模拟消息恢复、交还和断开均通过。')
  }
  }
}catch(e){
  log('incomplete',{stage,reason:String(e.message).slice(0,220)})
  process.exitCode=1
}finally{
  try {await ask?.('stop')}catch{}
  await ctx?.dispose?.()
  if(dir && dirname(dir)===temp && /^aivd-live-[a-zA-Z0-9]{6}$/.test(basename(dir)) && realpathSync(dir)===dir){
    rmSync(dir,{recursive:true,force:true,maxRetries:3})
  }
}
