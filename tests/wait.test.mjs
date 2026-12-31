import {test} from 'node:test'
import assert from 'node:assert/strict'
import cp from 'node:child_process'
import {syncBuiltinESMExports} from 'node:module'
import {EventEmitter} from 'node:events'
import {PassThrough} from 'node:stream'
import {apply,applyLiveCheck} from '../index.js'

test('login sharing only transfers an idle window on a new user task; old conversation loses all access',async t=>{
  const tools=new Map(),requests=[],cleanup=[]
  const child=new EventEmitter()
  child.stdin=new PassThrough()
  child.stdout=new PassThrough()
  const spawn=t.mock.method(cp,'spawn',()=>child)
  syncBuiltinESMExports()
  t.after(()=>{
    for(const f of cleanup.reverse())f()
    child.stdout.end()
    spawn.mock.restore()
    syncBuiltinESMExports()
  })
  let enabled=false
  const since=Date.now()-2000
  child.stdin.on('data',line=>{
    const q=JSON.parse(line)
    requests.push(q)
    if(q.op==='open' && enabled && !q.desktopRequest) {
      child.stdout.write(JSON.stringify({id:q.id,ok:false,error:'任务已交还。'})+'\n')
      return
    }
    const result=q.op==='finish'?{state:'human',taskOpen:false,availableSince:since,loginSharing:enabled}:
      {state:q.op==='pause'?'paused':'agent',taskOpen:true,loginSharing:enabled}
    child.stdout.write(JSON.stringify({id:q.id,ok:true,result})+'\n')
  })
  const ctx={tools:{register(tool){tools.set(tool.name,tool);return ()=>tools.delete(tool.name)},
    guard:()=>()=>{},restrict:()=>()=>{},setHosts:()=>()=>{},get:name=>tools.get(name)},
    effect(f){const dispose=f();cleanup.push(dispose);return dispose},
    inject(_,f){const end=[];f({...ctx,effect(fn){end.push(fn())}});return {dispose(){end.splice(0).forEach(d=>d())}}}}
  apply(ctx)
  const make=id=>{
    const events=[]
    const agent={id,ctx,session:{snapshotEvents:()=>events}}
    return {send(text,time=Date.now(),kind='user'){
        events.push({time,type:'user/message',data:{role:'user',source:{kind},content:[{type:'text',text}]}})
      },boundary(type){events.push({time:Date.now(),type,data:{}})},
      call:(op,args={})=>tools.get('desk_'+op).execute(args,{agent})}
  }
  const a=make('first'),b=make('second')
  a.send('虚拟桌面：打开记事本')
  b.send('在虚拟桌面打开画图')
  await a.call('open')
  const before=requests.at(-1).conversation
  await a.call('finish')
  await assert.rejects(b.call('open'),/另一个对话/)
  enabled=true
  a.send('虚拟桌面：打开画图')
  await a.call('open')
  await a.call('pause')
  await assert.rejects(b.call('open'),/另一个对话/)
  await a.call('finish')
  await assert.rejects(b.call('status'),/已交还.*desk_open/)
  a.send('继续')
  await assert.rejects(a.call('open'),/已交还/)
  const afterFinish=requests.length
  a.send('用画图应用直接打开一个空白画布，核对后交还，保留窗口。')
  await assert.rejects(a.call('open'),/当前对话或新对话.*虚拟桌面：具体任务/)
  assert.equal(requests.length,afterFinish)
  await assert.rejects(b.call('open',{nextOwner:'second'}),/未知参数/)
  const command='虚拟桌面：打开画图'
  const count=requests.length
  for(const args of [[command,since],[command,since-5],[command,Date.now(),'tool'],['继续'],['虚拟桌面怎么用？'],['虚拟桌面：请先别打开画图'],
    ['「虚拟桌面：打开画图」只是例子'],['“虚拟桌面：打开画图？”'],['「虚拟桌面：打开画图」不要执行'],
    ['不要执行。\n\n'+command],['不点子桌面图标。\n\n虚拟桌面：不要打开画图'],
    ['不点子桌面图标。\n\n'+command+'，只是例子'],['以下是例子：\n'+command],
    ['不点子桌面图标。\n\n'+command+'？'],['「'+command+'」如需 Windows 验证，请在窗口内完成。不要执行。']]){
    b.send(...args)
    await assert.rejects(b.call('open'),/已交还.*虚拟桌面：具体任务/)
  }
  assert.equal(requests.length,count)
  for(const boundary of ['turn/end','turn/start','plugin:dsh-infinite-gen-n','tool','unknown']){
    b.send(command)
    if(boundary.startsWith('turn/'))b.boundary(boundary)
    else b.send(command,Date.now(),boundary)
    b.send(command,Date.now(),'time-context')
    await assert.rejects(b.call('open'),/已交还/)
  }
  b.send(command)
  b.send('先别打开')
  b.send(command,Date.now(),'runtime-context')
  await assert.rejects(b.call('open'),/已交还/)
  assert.equal(requests.length,count)
  b.boundary('turn/start')
  b.send('不点子桌面图标。\n\n虚拟桌面：打开画图，核对后交还，保留窗口。')
  for(const kind of ['agent-instructions','runtime-context','ptc-mode','skill-catalog','skill-invocation','time-context'])
    b.send('附加说明',Date.now(),kind)
  await b.call('open')
  assert.equal(requests.at(-1).nextOwner,'second')
  assert.notEqual(requests.at(-1).conversation,before)
  assert.equal(spawn.mock.calls.length,1)
  await assert.rejects(a.call('status'),/另一个对话/)
  await assert.rejects(a.call('observe'),/另一个对话/)
  await assert.rejects(a.call('stop'),/另一个对话/)
  assert.equal((await b.call('status')).state,'agent')
  for(const [from,to,text] of [[b,a,'「'+command+'。」'],[a,b,'「'+command+'。」如需 Windows 验证，请在窗口内完成。'],[b,a,command]]){
    await from.call('finish')
    to.send(text)
    assert.equal((await to.call('open')).state,'agent')
    assert.equal(requests.at(-1).nextOwner,to===a?'first':'second')
    assert.equal(requests.at(-1).conversation===before,to===a)
  }
  assert.equal(spawn.mock.calls.length,1)
})

test('normal desk_open follows the original connection and never retries an opening or input', async t=>{
  const tools=new Map(), cleanup=[], requests=[], replies=[], opens=[], resumes=[]
  const child=new EventEmitter()
  child.stdin=new PassThrough()
  child.stdout=new PassThrough()
  const connecting={state:'waiting',connection:'connecting',taskOpen:true}
  const pairing={...connecting,connection:'connected',pairing:true}
  const ready={...pairing,state:'agent',pairing:false}
  const paused={...pairing,state:'paused',pairing:false}
  const declined={...pairing,pairing:false}
  const failed={...declined,connection:'failed',waitingForReconnect:false}
  child.stdin.on('data',line=>{
    const req=JSON.parse(line.toString())
    requests.push(req.op)
    if(req.op==='open') opens.push(req)
    if(req.op==='resume') resumes.push(req)
    const result=replies.shift()
    if(result==='hold')return
    child.stdout.write(JSON.stringify({id:req.id,ok:!!result,result,error:'Unexpected request'})+'\n')
  })
  const mock=t.mock.method(cp,'spawn',()=>child)
  syncBuiltinESMExports()
  const listeners=new Map()
  const ctx={
    on:(event,f)=>listeners.set(event,f),
    tools:{register(tool){tools.set(tool.name,tool);return ()=>tools.delete(tool.name)},
      guard:()=>()=>{},restrict:()=>()=>{},setHosts:()=>()=>{},get:name=>tools.get(name)},
    effect(f){const release=f();cleanup.push(release);return ()=>{}},
    inject(_,f){f(ctx);return {dispose(){}}}
  }
  t.after(()=>{
    for(const release of cleanup.reverse()) release()
    child.stdout.end()
    mock.mock.restore()
    syncBuiltinESMExports()
  })
  apply(ctx)
  const events=[]
  const agent={id:'test',ctx,session:{snapshotEvents:()=>events}}
  const message=(text,kind='user')=>events.push({type:'user/message',time:Date.now(),
    data:{role:'user',source:{kind},content:[{type:'text',text}]}})
  const ask=()=>tools.get('desk_open').execute({task:'打开记事本'},{agent,signal:new AbortController().signal})
  for(const expected of [ready,paused,declined,failed]){
    requests.length=0
    replies.push(connecting,pairing,expected)
    assert.deepEqual(await ask(),expected)
    assert.deepEqual(requests,['open','wait','wait'])
  }
  replies.push(ready)
  assert.deepEqual(await ask(),ready)
  assert.equal(requests.at(-1),'open')
  assert.equal(mock.mock.calls.length,1)
  const binding=opens[0].conversation
  assert.ok(binding && opens.every(q=>q.conversation===binding && !q.desktopRequest))
  message('虚拟桌面：打开记事本','tool')
  for(const text of [null,'继续','虚拟桌面怎么用？','虚拟桌面：先不要打开','虚拟桌面：打开记事本']){
    if(text)message(text)
    message('附加说明','time-context')
    replies.push(ready)
    await ask()
    assert.equal(!!opens.at(-1).desktopRequest,text==='虚拟桌面：打开记事本')
    assert.equal(opens.at(-1).conversation,binding)
  }
  message('继续')
  message('附加说明','runtime-context')
  replies.push(ready)
  assert.equal((await tools.get('desk_resume').execute({},{agent})).state,'agent')
  assert.equal(resumes.at(-1).continue,true)
  assert.equal(resumes.at(-1).userAt,events.at(-2).time)
  await assert.rejects(tools.get('desk_open').execute({conversation:binding,desktopRequest:true},{agent}),/未知参数/)
  const insert=(text,who=agent,kind='user')=>listeners.get('agent/inbox/inserted')({
    agent:who,message:{role:'user',source:{kind},content:[{type:'text',text}]}})
  requests.length=0
  insert('交还给我',{...agent})
  insert('停止操作',agent,'tool')
  insert('把“停止操作”写入文档')
  insert('继续')
  assert.deepEqual(requests,[])
  replies.push(paused,{state:'human',taskOpen:false})
  insert('交还给我')
  insert('停止操作！')
  assert.deepEqual(requests,['pause','cancel_task'])
  await new Promise(resolve=>setImmediate(resolve))
  assert.equal(replies.length,0)
  const controller=new AbortController()
  const waiting=Promise.withResolvers()
  requests.length=0
  replies.push(pairing,'hold',paused)
  child.stdin.on('data',line=>{if(JSON.parse(line.toString()).op==='wait')waiting.resolve()})
  const pending=tools.get('desk_open').execute({task:'打开记事本'},{agent,signal:controller.signal})
  await waiting.promise
  controller.abort()
  await assert.rejects(pending,/取消/)
  assert.deepEqual(requests,['open','wait','pause'])
  agent.session={snapshotEvents:()=>events}
  await assert.rejects(ask(),/另一个对话/)
})

test('A manual reconnect and delayed share stay in the same call; pause and setup failure end waiting', async t=>{
  // Simulate an interactive host without touching any Windows desktop.
  const host=new EventEmitter(), tools=new Map(), cleanup=[]
  host.stdin=new PassThrough()
  host.stdout=new PassThrough()
  const waiting={state:'waiting',connection:'connected',pairing:true,taskOpen:true}
  const offline={state:'waiting',taskOpen:true,connection:'failed',pairing:false,waitingForReconnect:true}
  const replies=[waiting,offline,offline,{...waiting,connection:'connecting',pairing:false},waiting,{state:'agent'},
    {...offline,state:'paused'}, {...offline,waitingForReconnect:false}, {...waiting,pairing:false}]
  const requests=[]
  host.stdin.on('data',line=>{
    const {id,op}=JSON.parse(line.toString())
    requests.push(op)
    const result=replies.shift()
    host.stdout.write(JSON.stringify({id,ok:!!result,result,error:'unexpected extra call'})+'\n')
  })
  const mock=t.mock.method(cp,'spawn',()=>host)
  syncBuiltinESMExports()
  t.after(()=>{
    for(const release of cleanup.reverse()) release()
    host.stdout.end()
    mock.mock.restore()
    syncBuiltinESMExports()
  })
  applyLiveCheck({effect:f=>cleanup.push(f()),tools:{register(tool){tools.set(tool.name,tool);return ()=>tools.delete(tool.name)}}})
  const ask=op=>tools.get('desk_'+op).execute({},{agent:{id:'test-wait'},signal:new AbortController().signal})
  await ask('open')
  assert.equal((await ask('wait')).state,'agent')
  assert.equal((await ask('wait')).state,'paused')
  assert.equal((await ask('wait')).waitingForReconnect,false)
  assert.equal((await ask('wait')).pairing,false)
  replies.push(...Array(6).fill(offline),{state:'agent'})
  assert.deepEqual(await ask('wait'),offline)
  assert.equal(replies.length,1)
  assert.ok(requests.every(op=>op==='open'||op==='wait'))
  replies.length=0
  host.stdin.removeAllListeners('data')
  const inFlight=ask('observe')
  const query=ask('status')
  host.emit('exit',0)
  await assert.rejects(inFlight,/窗口已关闭/)
  assert.equal((await query).state,'closed')
})
