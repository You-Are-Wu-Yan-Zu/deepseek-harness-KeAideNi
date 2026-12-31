import {createRequire} from 'node:module'
import {pathToFileURL} from 'node:url'
import assert from 'node:assert/strict'
import {resolve} from 'node:path'
import {setTimeout as delay} from 'node:timers/promises'

const req=createRequire(resolve(process.argv.slice(2).find(a=>!a.startsWith('--'))??'D:/deepseek harness','resources/app/dsh/package.json'))
const lib=id=>import(pathToFileURL(req.resolve('@deepseek-ai/'+id)))
const {Context}=await lib('cordis')
const {createScope}=await lib('dsh-scope')
const {ToolsService,projectToolSchema}=await lib('dsh-tools')
const Native=await lib('dsh-tool-registry-native')
const ctx=new Context()
const {SystemPrompt}=await lib('dsh-system-prompt')
  const sections=new Map()
  ctx.provide('systemPrompt',{tools:()=>()=>{},getSectionOrder:SystemPrompt.prototype.getSectionOrder,section:s=>{sections.set(s.name,s);return ()=>sections.delete(s.name)}})
ctx.provide('attachments',{saveImage(){throw Error('This check must not receive screenshots')}})
ctx.plugin(ToolsService);ctx.plugin(Native)
const plug=await import(new URL('../index.js',import.meta.url))
const fork=ctx.plugin(plug)
const events=[]
const agent={id:'check-05',session:{snapshotEvents:()=>events}}, other={id:'other'}
const first=createScope(ctx,agent),second=createScope(ctx,other)
agent.ctx=first.ctx; other.ctx=second.ctx
const ask=(op,args={},who=agent,signal=new AbortController().signal)=>ctx.tools.get('desk_'+op,who).execute(args,{agent:who,signal})
const open=process.argv.includes('--connect') || process.argv.includes('--occupied')
try {
  for(let i=0;i<100;i++){
    await delay(50)
    try { if(ctx.tools.getAll().length===18) break }
    catch(e){if(!e.message.includes('tool registry is unavailable')) throw e}
  }
  const names=ctx.tools.getAll().map(t=>projectToolSchema(t,false).name)
  console.log('Mounted:',names);assert.equal(names.length,18)
  const guid=sections.get('aivd:local-child-desktop')
  assert.ok(Number.isFinite(guid.order));assert.match(guid.text({scope:agent}),/desk_finish/)
  assert.equal((await ask('status')).state,'closed')
  if(open){
    const remove=ctx.tools.register({name:'computer_screenshot',description:'isolation sentinel',
      parameters:{type:'object',properties:{},additionalProperties:false},output:{schema:{type:'object'},render:()=>[]},execute(){throw Error('unreachable')}})
    const task='检查本机子桌面授权前的工具范围'
    let s=await ask('open',{task})
    assert.equal(s.task,task)
    assert.ok(!ctx.tools.get('computer_screenshot',agent))
    assert.ok(ctx.tools.get('computer_screenshot',other))
    for(let i=0;i<250 && s.connection==='connecting';i++){
      await delay(400);s=await ask('status')
    }
    console.log('Local desktop:',s)
    assert.equal(s.state,'waiting')
    if(process.argv.includes('--occupied')){
      assert.equal(s.connection,'failed');assert.match(s.next,/其他窗口/)
    } else {
      assert.equal(s.connection,'connected');assert.match(s.source,/子会话 \d+/)
    }
    assert.deepEqual(s.actions,[])
    await assert.rejects(ask('observe'),/共享|暂停|用户操作/)
    await assert.rejects(ask('status',{},other),/另一个/)
    await assert.rejects(ask('observe',{},other),/另一个/)
    if(!process.argv.includes('--occupied')){
      const cancel=new AbortController()
      const waiting=ask('wait')
      const status=ask('status',{},agent,cancel.signal)
      cancel.abort()
      await assert.rejects(status,/查询已取消/)
      assert.ok((await ask('status')).pairing)
      assert.equal((await ask('pause')).state,'paused')
      const paused=await waiting
      assert.equal(paused.state,'paused')
      assert.equal(paused.pairing,false)
      assert.equal((await ask('resume')).state,'paused')
      await delay(75)
      events.push({type:'user/message',time:Date.now(),data:{source:{kind:'user'},role:'user',content:[{type:'text',text:'继续刚才的操作'}]}})
      const resumed=await ask('resume')
      assert.equal(resumed.state,'waiting')
      assert.ok(resumed.pairing)
      console.log('Isolated cancellation, pause during pairing and fresh resume: OK')
    }
    const done=await ask('finish')
    assert.equal(done.task,null)
    assert.ok(!done.taskOpen && !done.pairing)
    assert.ok(ctx.tools.get('computer_screenshot',agent))
    const again=await ask('open',{task:'第二项任务：重新等待共享'})
    assert.ok(again.taskOpen && !again.continuous && !again.step)
    assert.ok(!ctx.tools.get('computer_screenshot',agent))
    if(!process.argv.includes('--occupied')){
      assert.equal(again.source,s.source)
      assert.ok(again.pairing)
      await delay(350)
      assert.ok((await ask('status')).pairing)
      assert.equal((await ask('status')).state,'waiting')
    }
    console.log('Repeated task, listener and task scope: OK')
    await assert.rejects(ask('observe'),/共享|暂停|用户操作/)
    await ask('finish')
    await first.dispose()
    assert.equal((await ask('status',{},other)).state,'closed')
    assert.ok(ctx.tools.get('computer_screenshot',other))
    if(!process.argv.includes('--occupied')){
      let next=await ask('open',{task:'新对话重新连接，不共享'},other)
      for(let i=0;i<250&&next.connection==='connecting';i++){await delay(400);next=await ask('status',{},other)}
      assert.equal(next.connection,'connected',next.next)
      assert.ok(next.pairing && next.state==='waiting')
      await second.dispose()
      assert.equal((await ask('status')).state,'closed')
      console.log('Immediate transfer to a new conversation after finish + dispose: OK')
    }
    remove()
    assert.equal((await ask('stop')).state,'closed')
    await assert.rejects(ask('observe'),/desk_open/)
    console.log('Consent, owner isolation and close: OK')
  }
  await fork.dispose();assert.equal(ctx.tools.getAll().length,0);console.log('Unload: OK')
} finally {await first.dispose();await second.dispose();await ctx.dispose?.()}
