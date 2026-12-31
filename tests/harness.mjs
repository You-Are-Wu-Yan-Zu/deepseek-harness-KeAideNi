import {createRequire} from 'node:module'
import {pathToFileURL} from 'node:url'
import assert from 'node:assert/strict'
import {resolve} from 'node:path'
import {setTimeout as delay} from 'node:timers/promises'

const req=createRequire(resolve(process.argv.slice(2).find(a=>!a.startsWith('--'))??'D:/deepseek harness','resources/app/dsh/package.json'))
const lib=id=>import(pathToFileURL(req.resolve('@deepseek-ai/'+id)))
const {Context}=await lib('cordis')
const {createScope,scopeTarget}=await lib('dsh-scope')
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
    try { if(ctx.tools.getAll().length===22) break }
    catch(e){if(!e.message.includes('tool registry is unavailable')) throw e}
  }
  const names=ctx.tools.getAll().map(t=>projectToolSchema(t,false).name)
  console.log('Mounted:',names);assert.equal(names.length,22)
  const guid=sections.get('aivd:local-child-desktop')
  assert.ok(Number.isFinite(guid.order));assert.match(guid.text({scope:agent}),/desk_finish/)
  assert.equal((await ask('status')).state,'closed')
  await ctx.serial(scopeTarget(agent,agent),'agent/created',{agent,source:'startup'})
  await ctx.serial(scopeTarget(other,other),'agent/created',{agent:other,source:'startup'})
  const sentinel=ctx.tools.register({name:'computer_click',description:'primary desktop sentinel',
    parameters:{type:'object',properties:{},additionalProperties:false},output:{schema:{type:'object'},render:()=>[]},execute(){throw Error('unreachable')}})
  let generalCalls=0
  const localTool=name=>({name,description:'same-scope sentinel',
    parameters:{type:'object',properties:{},additionalProperties:false},output:{schema:{type:'object'},render:()=>[]},
    execute(){generalCalls++;return {}}})
  let localTools
  const provider=first.ctx.inject(['tools'],scoped=>{localTools=scoped.tools})
  await provider
  const local=localTools.register(localTool('cua_run_code'))
  const callLocal=async name=>(await ctx.tools.execute({agent,signal:new AbortController().signal,
    calls:[{id:'scope-check',name,arguments:'{}',type:'tool_call'}]})).results[0].result
  const claim=(text,turn=1,kind='user')=>ctx.emit(scopeTarget(agent,agent),'agent/inbox/claimed',
    {agent,turn,message:{role:'user',source:{kind},content:[{type:'text',text}]}})
  claim('虚拟桌面怎么用？')
  claim('不要打开虚拟桌面')
  claim('虚拟桌面：打开浏览器',1,'tool')
  assert.ok(ctx.tools.get('computer_click',agent))
  assert.ok(ctx.tools.get('cua_run_code',agent))
  claim('在虚拟桌面打开浏览器')
  const late=localTools.register(localTool('late_local_tool'))
  assert.deepEqual(ctx.tools.getAll(agent).map(t=>t.name).sort(),names.slice().sort())
  for(const tool of ['cua_run_code','late_local_tool']){
    assert.ok(!ctx.tools.get(tool,agent))
    assert.ok(ctx.tools.checkGuards({agent,name:tool}))
    assert.equal((await callLocal(tool)).isError,true)
  }
  assert.equal(generalCalls,0)
  assert.equal(ctx.tools.checkGuards({agent:other,name:'cua_run_code'}),undefined)
  assert.ok(!ctx.tools.get('computer_click',agent) && ctx.tools.get('desk_open',agent))
  assert.ok(ctx.tools.get('computer_click',other))
  assert.equal((await ask('status')).state,'closed')
  ctx.emit('session/event',agent.session,{type:'turn/end',data:{turn:1}})
  assert.ok(ctx.tools.get('computer_click',agent))
  assert.equal(ctx.tools.checkGuards({agent,name:'cua_run_code'}),undefined)
  assert.ok(!(await callLocal('cua_run_code')).isError)
  assert.equal(generalCalls,1)
  late()
  claim('虚拟桌面：整理表格',2)
  assert.ok(!ctx.tools.get('computer_click',agent))
  ctx.emit(scopeTarget(agent,agent),'agent/status',{agent,status:'idle'})
  assert.ok(ctx.tools.get('computer_click',agent))
  sentinel()
  console.log('Natural requests: child-only from first step, other conversation unaffected, cleanup OK')
  if(open){
    const remove=ctx.tools.register({name:'computer_screenshot',description:'isolation sentinel',
      parameters:{type:'object',properties:{},additionalProperties:false},output:{schema:{type:'object'},render:()=>[]},execute(){throw Error('unreachable')}})
    const task='检查本机子桌面授权前的工具范围'
    // desk_open now stays pending through sign-in. Inspect progress with
    // desk_status and pause before the test attempts a second task.
    async function openToPairing(task,who=agent) {
      if(process.argv.includes('--occupied'))return ask('open',{task},who)
      const opened=ask('open',{task},who)
      let settled=false
      opened.then(()=>{settled=true},()=>{settled=true})
      for(let i=0;i<250;i++){
        await delay(400)
        if(settled)return await opened
        const s=await ask('status',{},who)
        if(s.pairing){
          assert.equal(s.state,'waiting')
          assert.equal((await ask('pause',{},who)).state,'paused')
          assert.equal((await opened).state,'paused')
          await delay(70)
          events.push({type:'user/message',time:Date.now(),data:{source:{kind:'user'},role:'user',content:[{type:'text',text:'继续'}]}})
          return ask('resume',{},who)
        }
      }
      throw Error('Timed out before the desktop was ready')
    }
    other.session={snapshotEvents:()=>events}
    claim('虚拟桌面：检查工具范围',3)
    let s=await openToPairing(task)
    assert.equal(s.task,task)
    ctx.emit('session/event',agent.session,{type:'turn/end',data:{turn:3}})
    assert.ok(!ctx.tools.get('cua_run_code',agent))
    assert.equal((await callLocal('cua_run_code')).isError,true)
    assert.equal(generalCalls,1)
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
    assert.ok(ctx.tools.get('cua_run_code',agent))
    const again=await openToPairing('第二项任务：重新等待共享')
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
    claim('虚拟桌面：检查工具范围',4)
    await ask('finish')
    assert.ok(!ctx.tools.get('cua_run_code',agent))
    ctx.emit('session/event',agent.session,{type:'turn/end',data:{turn:4}})
    assert.ok(ctx.tools.get('cua_run_code',agent))
    local()
    await first.dispose()
    assert.equal((await ask('status',{},other)).state,'closed')
    assert.ok(ctx.tools.get('computer_screenshot',other))
    if(!process.argv.includes('--occupied')){
      let next=await openToPairing('新对话重新连接，不共享',other)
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
  } else local()
  await fork.dispose();assert.equal(ctx.tools.getAll().length,0);console.log('Unload: OK')
} finally {await first.dispose();await second.dispose();await ctx.dispose?.()}
