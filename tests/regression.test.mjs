import {test} from 'node:test'
import assert from 'node:assert/strict'
import cp from 'node:child_process'
import {syncBuiltinESMExports} from 'node:module'
import {EventEmitter} from 'node:events'
import {PassThrough} from 'node:stream'
import {applyLiveCheck} from '../index.js'

const frame='a'.repeat(32)
const png='iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII='
const image={width:1,height:1,attachmentId:'fixture',mediaType:'image/png',bytes:Buffer.from(png,'base64').length}
async function mockHost(t,saveImage=async()=>image) {
  const host=new EventEmitter(),tools=new Map(),cleanup=[],events=[],ops=[]
  host.stdin=new PassThrough()
  host.stdout=new PassThrough()
  host.valid=true
  host.stdin.on('data',line=>{
    const q=JSON.parse(line)
    ops.push(q)
    if(q.op==='wait')return
    const result=q.op==='check_frame'?{valid:host.valid && q.frame===frame}
      :q.op==='save_text'?{sent:true,step:4,frame,png,width:1,height:1,createdFile:q.fileName,desktopFiles:'shared',desktopContentVerified:true}
      :['observe','type','zoom'].includes(q.op)?{png,frame,width:1,height:1,sent:q.op==='type',launchableApps:['browser','edge','paint']}
      :{state:q.op==='pause'?'paused':'agent'}
    host.stdout.write(JSON.stringify({id:q.id,ok:true,result})+'\n')
  })
  const mock=t.mock.method(cp,'spawn',()=>host)
  syncBuiltinESMExports()
  t.after(()=>{
    for(const release of cleanup.reverse())release()
    host.stdout.end()
    mock.mock.restore()
    syncBuiltinESMExports()
  })
  applyLiveCheck({effect:f=>cleanup.push(f()),tools:{register(tool){tools.set(tool.name,tool);return ()=>tools.delete(tool.name)}},attachments:{saveImage}})
  const agent={id:'regression',session:{snapshotEvents:()=>events}}
  const ask=(op,args={},signal=new AbortController().signal)=>tools.get('desk_'+op).execute(args,{agent,signal})
  await ask('open')
  return {ask,events,ops,host}
}

for(const interruption of ['pause','finish','stop','takeover','abort','none']){
  test('attachment delayed: '+interruption,async t=>{
    const started=Promise.withResolvers(),held=Promise.withResolvers()
    const {ask,host}=await mockHost(t,()=>{started.resolve();return held.promise})
    const abort=new AbortController()
    const pending=ask('observe',{},abort.signal)
    await started.promise
    if(interruption==='takeover')host.valid=false
    else if(interruption==='abort')abort.abort()
    else if(interruption!=='none')await ask(interruption)
    held.resolve(image)
    if(interruption==='none')assert.deepEqual((await pending).image,image)
    else await assert.rejects(pending,/失效/)
  })
}

test('a sent action is not retried on attachment failure',async t=>{
  const {ask,ops}=await mockHost(t,async()=>{throw Error('no storage')})
  const r=await ask('type',{frame,text:'👩‍💻'})
  assert.ok(r.sent && !r.verified && !r.image && !r.frame)
  assert.match(r.next,/禁止重复/)
  assert.equal(ops.filter(v=>v.op==='type').length,1)
  const file=await ask('save_text',{frame,fileName:'记.md',text:'内容'})
  assert.ok(file.sent && file.desktopContentVerified && !file.frame && !file.image)
  assert.equal(file.desktopFiles,'shared')
  assert.equal(file.createdFile,'记.md')
  assert.equal(file.step,4)
})
test('a desktop conversation can select controls, wait and deliver documents without arbitrary paths',async t=>{
  const {ask,ops}=await mockHost(t)
  await ask('observe',{until:'查询完成',timeoutMs:5000})
  await ask('observe',{read:'selection'})
  await ask('control',{frame,control:5})
  await ask('window',{frame,window:2,layout:'right'})
  await ask('save_office',{frame,fileName:'表.xlsx',text:'编号\t项目\n001\t水果'})
  await ask('save_office',{frame,fileName:'计算.xlsx',text:'数量\t单价\t小计\n3\t1.4\t=A2*B2',mode:'calculate',decimalColumns:'B,C'})
  assert.equal(ops.at(-1).mode,'calculate')
  assert.equal(ops.at(-1).decimalColumns,'B,C')
  await ask('save_office',{frame,fileName:'记.docx',text:'# 标题\n内容'})
  await ask('open_file',{frame,fileName:'表.xlsx'})
  assert.equal(ops.at(-1).fileName,'表.xlsx')
  const count=ops.length
  for(const args of [{until:' '},{timeoutMs:500},{until:'结果',findApp:'Excel'},{until:'结果',timeoutMs:16000}])
    await assert.rejects(ask('observe',args))
  for(const fileName of ['产品.xlsm','表.csv','..\\其它.xlsx','LPT1.docx','foo.js.docx'])
    await assert.rejects(ask('save_office',{frame,fileName,text:'example'}))
  await assert.rejects(ask('save_text',{frame,fileName:'文档.docx',text:'文字'}))
  await assert.rejects(ask('save_office',{frame,fileName:'表.docx',text:'文字',mode:'calculate'}))
  await assert.rejects(ask('save_office',{frame,fileName:'表.xlsx',text:'文字',decimalColumns:'$C'}))
  await assert.rejects(ask('save_office',{frame,fileName:'宽.xlsx',text:'x\t'.repeat(64)}))
  await assert.rejects(ask('open_file',{frame,fileName:'../本机.txt'}))
  await assert.rejects(ask('control',{frame,control:0}))
  await assert.rejects(ask('window',{frame,window:1,layout:'close'}))
  assert.equal(ops.length,count)
})

test('cancelling a wait ignores the late reply and leaves the window open',async t=>{
  const {ask,ops,host}=await mockHost(t)
  const ctrl=new AbortController()
  const wait=ask('wait',{},ctrl.signal)
  const id=ops.at(-1).id
  ctrl.abort()
  await assert.rejects(wait,/查询已取消/)
  host.stdout.write(JSON.stringify({id,ok:true,result:{state:'closed'}})+'\n')
  assert.equal((await ask('status')).state,'agent')
  assert.equal(host.stdin.writableEnded,false)
})

test('explicit resume messages and validation boundaries',async t=>{
  const {ask,ops,events}=await mockHost(t)
  for(const text of ['继续一下','继续刚才的操作','继续帮我做完','不要继续','先别操作','继续吗？']){
    events.push({type:'user/message',time:Date.now(),data:{role:'user',source:{kind:'user'},content:[{type:'text',text}]}})
    await ask('resume')
    assert.equal(ops.at(-1).continue,['继续一下','继续刚才的操作','继续帮我做完'].includes(text))
  }
  for(const fileName of ['a.md','记.md','表.csv','内容.tsv','样例.json','结果.log'])
    await ask('save_text',{frame,fileName,text:'字'.repeat(32000)})
  await assert.rejects(ask('save_text',{frame,fileName:'a.md',text:'字'.repeat(32001)}),/长度/)
  await ask('type',{frame,text:'a'.repeat(2000)})
  await ask('type',{frame,text:'2026\n👩‍💻',mode:'document'})
  await assert.rejects(ask('type',{frame,text:'a'.repeat(2001)}),/长度/)
  await assert.rejects(ask('type',{frame,text:'验‍证码'}),/敏感/)
  await assert.rejects(ask('zoom',{frame,x:3,y:0,width:1,height:5,detail:'other'}),/参数/)
})

test('browser, delayed observation and installed app lookup stay within the child tool contract',async t=>{
  const {ask,ops}=await mockHost(t)
  await ask('observe',{findApp:'画图',delayMs:900})
  assert.equal(ops.find(q=>q.op==='observe').findApp,'画图')
  assert.deepEqual((await ask('observe',{findApp:'浏览器'})).directApps,['browser','edge'])
  assert.deepEqual((await ask('observe',{findApp:'Edge'})).directApps,['edge'])
  assert.deepEqual((await ask('observe',{findApp:'Chrome'})).directApps,[])
  for(const app of ['edge','chrome','browser']){
    await ask('launch',{frame,app,url:'https://example.org/@group?q=中文'})
    assert.equal(ops.at(-1).app,app)
  }
  await ask('launch',{frame,app:'installed',appId:3})
  await ask('switch',{frame,window:75})
  const sent=ops.length
  for(const url of ['file:///C:/sample','javascript:void(0)','--new-window','https://user@example.org','http://','https://example.org\n--other'])
    await assert.rejects(ask('launch',{frame,app:'edge',url}),/参数/)
  for(const args of [{app:'notepad',url:'https://example.org'},{app:'installed'},{app:'edge',appId:9},{app:'installed',appId:0}])
    await assert.rejects(ask('launch',{frame,...args}),/参数|appId/)
  await assert.rejects(ask('observe',{delayMs:10001}),/参数/)
  await assert.rejects(ask('observe',{findApp:'C:\\Apps'}),/参数/)
  assert.equal(ops.length,sent)
})
