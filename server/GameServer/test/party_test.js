// [테스트 전용] v8 파티 시나리오 (game-spec 18.9) — test/party 설정으로 띄운 서버
// 사용: node party_test.js [host] [port]
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10506);

const bot = async (label, name, team, mode = 0, code = '') => { const b = new Bot(label, HOST, PORT); await b.connect(); b.me = await b.enter(name, team, mode, code); return b; };
const info = (b) => b.last(T.SC_PARTY_INFO);
const invite = (from, to) => from.send(new W(T.CS_PARTY_INVITE).u32(to.id));
const reply = (b, inviter, accept) => b.send(new W(T.CS_PARTY_REPLY).u32(inviter.id).u8(accept ? 1 : 0));

(async () => {
  console.log('== 코드 생성 · 참가');
  const a = await bot('A', 'Alpha', 0, 1);
  const ia = await a.wait(T.SC_PARTY_INFO);
  const code = ia && ia.code;
  check(ia && /^[ABCDEFGHJKMNPQRSTUVWXYZ2-9]{6}$/.test(code) && ia.leader === a.id && ia.members.length === 1, `파티 만들고 시작 → 코드 ${code}, 파티장 A`);
  const b = await bot('B', 'Bravo', 1, 2, code);
  check(b.me && b.me.result === 0 && b.me.team === 0, `코드 참가 → 파티 진영(L)으로 (요청 R 무시) team ${b.me && b.me.team}`);
  const ia2 = await a.wait(T.SC_PARTY_INFO, m => m.members.length === 2);
  check(ia2 && ia2.members[1].id === b.id && ia2.members[1].alive === 1, 'A가 2명 파티 정보 수신');
  const bad = new Bot('X', HOST, PORT); await bad.connect(); const ex = await bad.enter('Bad', 0, 2, 'ZZZZZZ');
  check(ex && ex.result === 5, `없는 코드 → PARTY_NOT_FOUND(5) → ${ex && ex.result}`);
  const c = await bot('C', 'Charlie', 0, 2, code.toLowerCase());
  check(c.me && c.me.result === 0, '소문자 코드도 참가');
  await a.wait(T.SC_PARTY_INFO, m => m.members.length === 3);

  console.log('== 게임 안 초대');
  const d = await bot('D', 'Delta', 0);
  await sleep(200);
  invite(a, d);
  const inv = await d.wait(T.SC_PARTY_INVITE);
  check(inv && inv.inviter === a.id && inv.inviterName === 'Alpha', 'D가 A의 초대 수신');
  reply(d, a, true);
  const id4 = await d.wait(T.SC_PARTY_INFO, m => m.members.length === 4);
  check(id4 && id4.code === code, '초대 수락 → 4명');
  const e = new Bot('E', HOST, PORT); await e.connect(); const ee = await e.enter('Echo', 0, 2, code);
  check(ee && ee.result === 6, `4명 찬 파티 코드 참가 → PARTY_FULL(6) → ${ee && ee.result}`);
  const f = await bot('F', 'Foxtrot', 0);
  await sleep(200);
  a.drop(T.SC_PARTY_RESULT);
  invite(a, f);
  const fr = await a.wait(T.SC_PARTY_RESULT);
  check(fr && fr.code === 3, `가득 찬 파티로 초대 → 결과 3 (가득 참) → ${fr && fr.code}`);
  const r1 = await bot('R', 'Romeo', 1);
  await sleep(200);
  a.drop(T.SC_PARTY_RESULT);
  invite(a, r1);
  const rr = await a.wait(T.SC_PARTY_RESULT);
  check(rr && rr.code === 1, '상대 진영은 초대할 수 없음 (결과 1)');

  console.log('== 나가기 · 거절 · 시간 초과');
  c.send(new W(T.CS_PARTY_LEAVE));
  const cLeft = await c.wait(T.SC_PARTY_INFO, m => m.members.length === 0);
  const a3 = await a.wait(T.SC_PARTY_INFO, m => m.members.length === 3);
  check(cLeft && a3, 'C 나가기 → C는 파티 없음, 나머지 3명');
  const g = await bot('G', 'Golf', 0);
  await sleep(200);
  a.drop(T.SC_PARTY_RESULT);
  invite(a, g); await g.wait(T.SC_PARTY_INVITE);
  await a.wait(T.SC_PARTY_RESULT, m => m.code === 0);
  reply(g, a, false);
  const dec = await a.wait(T.SC_PARTY_RESULT);
  check(dec && dec.code === 5, '초대 거절 → 초대한 사람에게 결과 5');
  invite(a, g); await g.wait(T.SC_PARTY_INVITE);
  await a.wait(T.SC_PARTY_RESULT, m => m.code === 0);
  const to = await a.wait(T.SC_PARTY_RESULT, () => true, 2500);
  check(to && to.code === 6, 'party_invite_ms(1.5초) 동안 답이 없으면 결과 6');

  console.log('== 정원 경합 (코드 참가 + 초대 수락 동시)');
  invite(a, g); await g.wait(T.SC_PARTY_INVITE);
  const h = new Bot('H', HOST, PORT); await h.connect();
  reply(g, a, true);
  h.send(h.enterPacket('Hotel', 0, 2, code));
  const eh = await h.wait(T.SC_ENTER_GAME);
  await sleep(500);
  const gIn = (info(g) || { members: [] }).members.length > 0;
  const hIn = eh && eh.result === 0;
  if (hIn) {   // H가 이기면(Windows에서 흔함) enter()를 거치지 않았으므로 id·위치·시각 오프셋을 직접 채운다
    h.me = eh; h.x = eh.x; h.z = eh.z; h.id = eh.id; h.team = eh.team;
    const s0 = h.now(); h.send(new W(T.CS_PING).u32(s0));
    const pg = await h.wait(T.SC_PONG);
    if (pg) h.offset = pg.server + (h.now() - s0) / 2 - h.now();
  }
  const final = info(a);
  check(final && final.members.length === 4 && (gIn !== hIn), `정원 4명 유지 (G ${gIn ? '참가' : '실패'}, H ${hIn ? '참가' : 'result ' + (eh && eh.result)})`);
  const m4 = gIn ? g : h;

  console.log('== 파티장 · 추방');
  a.send(new W(T.CS_PARTY_LEAVE));
  const lead = await b.wait(T.SC_PARTY_INFO, m => m.members.length === 3 && !m.members.some(x => x.id === a.id));
  check(lead && lead.leader === b.id, '파티장이 나가면 가장 먼저 들어온 B가 파티장');
  d.drop(T.SC_PARTY_RESULT);
  d.send(new W(T.CS_PARTY_KICK).u32(b.id));
  const np = await d.wait(T.SC_PARTY_RESULT);
  check(np && np.code === 4, '파티장이 아니면 추방 불가 (결과 4)');
  b.send(new W(T.CS_PARTY_KICK).u32(d.id));
  const kd = await d.wait(T.SC_PARTY_RESULT, m => m.code === 7);
  const kdi = await d.wait(T.SC_PARTY_INFO, m => m.members.length === 0);
  check(kd && kdi, '추방된 D: 결과 7 + 파티 없음');
  b.drop(T.SC_PARTY_POS);   // 앞에서 받은(예: A+B 2인 시절) 위치 패킷이 먼저 걸리지 않게
  const pos = await b.wait(T.SC_PARTY_POS, m => m.list.length === 2, 2500);
  check(pos && pos.list.some(x => x.id === m4.id && x.hp === 100 && x.respawnAt === 0), `SC_PARTY_POS (파티원 위치·HP) ${pos ? '' : 'none'} ${pos && !pos.list.some(x => x.id === m4.id && x.hp === 100 && x.respawnAt === 0) ? JSON.stringify(pos.list) + ' m4=' + m4.id : ''}`);

  console.log('== 사망 중 파티원 관전');
  await sleep(300);
  r1.x = r1.me.x; r1.z = r1.me.z;
  await r1.walkTo(b.x + 6, b.z);
  const dead = await r1.kill(b);
  check(dead !== null, 'B 사망');
  b.send(new W(T.CS_SPECTATE).u32(r1.id));
  const sp0 = await b.wait(T.SC_SPECTATE);
  check(sp0 && sp0.target === 0, '파티원이 아닌 대상 관전 거부');
  b.send(new W(T.CS_SPECTATE).u32(m4.id));
  const sp1 = await b.wait(T.SC_SPECTATE);
  check(sp1 && sp1.target === m4.id, '파티원 관전 → SC_SPECTATE');
  const bpos = await b.wait(T.SC_PARTY_POS, mm => mm.list.some(x => x.id === b.id && x.respawnAt > 0), 1500);
  check(bpos !== null, 'SC_PARTY_POS: 사망한 파티원의 부활 시각');
  b.drop(T.SC_MOVE);
  // m4가 B의 사망 지점 3x3(섹터 x 11~13) 밖(x ≥ 700)으로 가도 관전 기준점이 따라가 이동을 받는다
  await m4.walkTo(712, m4.z);
  const mv = await b.wait(T.SC_MOVE, mm => mm.id === m4.id && mm.x > 700, 500);
  check(mv !== null, '관전 중인 파티원을 따라 시야 이동 (사망 지점 3x3 밖의 이동도 받음)');
  const rsp = await b.wait(T.SC_RESPAWN, () => true, 12000);
  check(rsp !== null, '부활');

  console.log('== 코드 만료');
  for (const x of [b, m4]) x.close();
  await sleep(3000);
  const late = new Bot('L', HOST, PORT); await late.connect(); const el = await late.enter('Late', 0, 2, code);
  check(el && el.result === 5, `파티원이 모두 나가고 party_code_ttl_ms 뒤 코드 만료 → ${el && el.result}`);

  console.log(failures() ? `\n${failures()} FAILED` : '\nALL PASSED');
  process.exit(failures() ? 1 : 0);
})().catch(e => { console.error(e); process.exit(2); });
