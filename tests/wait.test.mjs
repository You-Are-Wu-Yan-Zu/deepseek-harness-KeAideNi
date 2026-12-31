import {test} from 'node:test'
import assert from 'node:assert/strict'
import cp from 'node:child_process'
import {syncBuiltinESMExports} from 'node:module'
import {EventEmitter} from 'node:events'
import {PassThrough} from 'node:stream'
import {applyLiveCheck} from '../index.js'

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
})
