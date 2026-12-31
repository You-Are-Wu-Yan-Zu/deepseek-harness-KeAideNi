import {test} from 'node:test'
import assert from 'node:assert/strict'
import {spawnSync} from 'node:child_process'
import {fileURLToPath} from 'node:url'
import {apply,displayName} from '../index.js'

const exe=fileURLToPath(new URL(`../app/${displayName}.exe`,import.meta.url))
const owner={agent:{id:'local-check'},signal:new AbortController().signal}

test('Only the local Windows desktop can be requested; no input before authorization',async t=>{
  const tools=new Map(),deferred=[]
  apply({tools:{register(tool){tools.set(tool.name,tool);return ()=>tools.delete(tool.name)}},
    effect(f){deferred.push(f())},attachments:{saveImage(){throw Error('Unexpected capture')}}})
  t.after(()=>deferred.reverse().forEach(f=>f()))
  const call=(name,args={},who=owner)=>tools.get('desk_'+name).execute(args,who)
  assert.equal(tools.size,22)
  assert.equal((await call('status')).state,'closed')
  await assert.rejects(call('open',{},{}),/对话/)
  await assert.rejects(call('open',{server:'other'}),/未知参数/)
  await assert.rejects(call('open',{source:'alternate'}),/未知参数/)
  await assert.rejects(call('open',{task:'  '}),/参数/)
  await assert.rejects(call('open',{task:'任务\n替换'}),/参数/)
  await assert.rejects(call('observe'),/desk_open/)
  const frame='a'.repeat(32)
  await assert.rejects(call('resume',{continue:true,userAt:Date.now()}),/未知参数/)
  assert.equal((await call('resume')).state,'closed')
  for(const fileName of ['../test.txt','C:\\Windows\\a.txt','PRN.txt','LPT1.md','a.exe','a.txt:Zone.Identifier','a .txt']){
    await assert.rejects(call('save_text',{frame,fileName,text:'内容'}),/参数/)
  }
  await assert.rejects(call('save_text',{frame,fileName:'排序结果.txt',text:'7、12、19\n结束'}),/desk_open/)
  await assert.rejects(call('type',{frame,text:'x\ny'}),/参数/)
  await assert.rejects(call('click',{frame,x:-1,y:1,button:'left'}),/参数/)
  await assert.rejects(call('drag',{frame,x:3,y:4,toX:4,toY:-1}),/参数/)
  await assert.rejects(call('zoom',{frame,x:0,y:0,width:0,height:10}),/参数/)
  await assert.rejects(call('switch',{frame,window:999}),/参数/)
  await assert.rejects(call('launch',{frame,app:'cmd'}),/参数/)
  await assert.rejects(call('launch',{frame,app:'notepad',args:['abc']}),/未知参数/)
  await assert.rejects(call('key',{frame,key:'Win+R'}),/参数/)
  await assert.rejects(call('key',{frame,key:'Ctrl+F'}),/desk_open/)
  await assert.rejects(call('scroll',{frame,x:10,y:10,steps:0}),/参数/)
  await assert.rejects(call('key',{frame,key:'Enter'}),/desk_open/)
  assert.equal((await call('pause')).state,'closed')
  assert.equal((await call('stop')).state,'closed')
})

test('Windows child-only initialization and control revocation without logging in', {skip:process.platform!=='win32'},()=>{
  function probe(flag){
    const p=spawnSync(exe,[flag],{encoding:'utf8',timeout:14000})
    assert.equal(p.status,0,p.stderr||p.error?.message)
    return p.stdout.trim()
  }
  const state=JSON.parse(probe('--check-windows'))
  assert.ok(state.activeX && state.childOnly && state.singleWindow && !state.connected)
  assert.ok(state.hoverContinues && state.previewClickExpands && state.clickPauses)
  assert.ok(state.fullWindow && state.floatingControls)
  assert.match(probe('--check-controls'),/PASS/)
  const info=JSON.parse(probe('--health'))
  assert.equal(info.app,displayName)
  if(info.child>0) assert.notEqual(info.child,info.console)
})
