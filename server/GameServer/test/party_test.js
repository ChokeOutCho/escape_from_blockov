// [테스트 전용] v9 파티 시나리오 (game-spec 19.11~19.12, 19.17-5/6/7) — test/party 설정으로 띄운 서버
//  타이틀 로비(만들기·참가·내보내기·봇 추가·시작) → 게임 안 파티(목록·위치·관전·나가기), 게임 안 생성·초대 없음
// 사용: node party_test.js [host] [port]
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10506);
const TOKEN = 'tok123';

const conn = async (label) => { const b = new Bot(label, HOST, PORT); await b.connect(); return b; };
const solo = async (label, name, team, token = '') => { const b = await conn(label); b.me = await b.enter(name, team, 0, '', token); return b; };
const lobbyInfo = (b, pred = () => true) => b.wait(T.SC_LOBBY_INFO, pred, 1500);
const lres = (b) => b.wait(T.SC_LOBBY_RESULT, () => true, 1500);
const humans = (m) => m.slots.filter(s => s.kind === 1).length;

(async () => {
  console.log('== 팀 선택: 진영 인원 조회 (입장 전)');
  const q = await conn('Q');
  q.send(new W(T.CS_TEAM_COUNT_REQ));
  const tc = await q.wait(T.SC_TEAM_COUNT, () => true, 1500);
  check(tc && tc.l === 0 && tc.r === 0, `CS_TEAM_COUNT_REQ → SC_TEAM_COUNT ${tc && tc.l}/${tc && tc.r}`);

  console.log('== 로비 만들기 · 참가');
  const a = await conn('A'); a.lobbyCreate('Alpha');
  const ra = await lres(a); const ia = await lobbyInfo(a);
  const code = ia && ia.code;
  check(ra && ra.code === 0 && ia && /^[ABCDEFGHJKMNPQRSTUVWXYZ2-9]{6}$/.test(code) && ia.leader === 0 && ia.mySlot === 0 && ia.slots[0].name === 'Alpha',
    `파티 만들기 → 코드 ${code}, 4칸 중 0번 = 파티장 A`);
  const b = await conn('B'); b.lobbyJoin('Bravo', code.toLowerCase());
  const ib = await lobbyInfo(b, m => humans(m) === 2);
  const ia2 = await lobbyInfo(a, m => humans(m) === 2);
  check(ib && ia2 && ib.mySlot === 1 && ib.slots[1].name === 'Bravo', '코드(소문자도)로 참가 → 2명, A도 갱신 수신');
  const x = await conn('X'); x.lobbyJoin('Bad', 'ZZZZZZ');
  check((await lres(x) || {}).code === 1, '없는 코드 → LOBBY 결과 1');
  const v = await conn('V'); v.send(new W(T.CS_LOBBY_JOIN).u32(8).name('Old').ascii(code, 6));
  check((await lres(v) || {}).code === 6, '버전 불일치 → 결과 6');
  const c = await conn('C'); c.lobbyJoin('Charlie', code); await lobbyInfo(c);

  console.log('== 봇 추가 · 가득 참 · 내보내기');
  a.send(new W(T.CS_LOBBY_BOT).u8(3).u8(1));
  const ibot = await lobbyInfo(a, m => m.slots[3].kind === 2);
  check(ibot && ibot.slots[3].name === 'Bot', '파티장 [봇 추가] → 3번 칸 봇');
  const d = await conn('D'); d.lobbyJoin('Delta', code);
  check((await lres(d) || {}).code === 2, '사람 3 + 봇 1 = 4칸 → 참가 거부(가득 참, 2)');
  b.drop(T.SC_LOBBY_RESULT);
  b.send(new W(T.CS_LOBBY_BOT).u8(3).u8(0));
  check((await lres(b) || {}).code === 3, '파티장이 아니면 봇 빼기 불가 (3)');
  a.drop(T.SC_LOBBY_INFO);     // 예전 정보(봇 넣기 전)와 헷갈리지 않게
  a.send(new W(T.CS_LOBBY_BOT).u8(3).u8(0));
  await lobbyInfo(a, m => m.slots[3].kind === 0);
  d.lobbyJoin('Delta', code);
  const id4 = await lobbyInfo(d, m => humans(m) === 4);
  check(id4 && id4.mySlot === 3, '봇을 빼면 자리가 생겨 D 참가 (4명)');
  a.drop(T.SC_LOBBY_INFO);
  a.send(new W(T.CS_LOBBY_KICK).u8(3));
  const dk = await d.wait(T.SC_LOBBY_RESULT, m => m.code === 5, 1500);
  const ia3 = await lobbyInfo(a, m => humans(m) === 3);
  check(dk && ia3, '파티장이 D를 내보냄 → D에게 결과 5, 3명');

  console.log('== 파티장 위임');
  a.send(new W(T.CS_LOBBY_LEAVE));
  const ib2 = await lobbyInfo(b, m => humans(m) === 2);
  check(ib2 && ib2.leader === 1, `파티장 A가 나가면 다음 사람(B, 1번 칸)이 파티장 → leader ${ib2 && ib2.leader}`);
  b.send(new W(T.CS_LOBBY_BOT).u8(0).u8(1));
  await lobbyInfo(b, m => m.slots[0].kind === 2);

  console.log('== 시작: 진영 자리 부족 → 거부, 다른 진영으로 시작 → 봇 요청');
  const z = await solo('Z', 'Zdummy', 0, TOKEN);           // 더미 프로세스 대신 (더미 토큰 연결)
  const fs = [];
  for (const n of ['Fox', 'Golf', 'Hotel']) fs.push(await solo(n, n, 0));    // L 사람 3 (team_human_max 4)
  await sleep(300);
  b.send(new W(T.CS_LOBBY_START).u8(0));
  check((await b.wait(T.SC_LOBBY_RESULT, m => m.code === 4, 1500)) !== null, 'L 사람 3 + 파티 2 > 4 → 시작 거부(진영 자리 부족, 4)');
  b.send(new W(T.CS_LOBBY_START).u8(1));
  const eb = await b.wait(T.SC_ENTER_GAME, () => true, 2000);
  const ec = await c.wait(T.SC_ENTER_GAME, () => true, 2000);
  check(eb && ec && eb.result === 0 && ec.result === 0 && eb.team === 1 && ec.team === 1, 'R로 시작 → 파티 사람 전원 입장 (진영 R)');
  await b.adopt(eb); await c.adopt(ec);
  const req = await z.wait(T.SC_DUMMY_REQUEST, () => true, 1500);
  check(req && req.code === code && req.team === 1 && req.count === 1, `더미 연결에 봇 요청 SC_DUMMY_REQUEST (코드·진영 R·1명) → ${req && JSON.stringify(req)}`);
  const pi = await b.wait(T.SC_PARTY_INFO, m => m.members.length === 2, 1500);
  check(pi && pi.leader === b.id, '게임 안 파티 2명, 파티장 B');
  const y = await conn('Y'); const ey = await y.enter('Ybot', 0, 2, code, TOKEN);
  check(ey && ey.result === 0 && ey.team === 1, '봇(더미 토큰)이 코드로 참가 → 파티 진영 R');
  if (ey && ey.result === 0) await y.adopt(ey);
  const pi3 = await b.wait(T.SC_PARTY_INFO, m => m.members.length === 3, 1500);
  check(pi3 !== null, '봇 합류 → 파티 3명');

  console.log('== 시작한 파티 · 게임 안 파티 기능');
  const late = await conn('L'); late.lobbyJoin('Late', code);
  check((await lres(late) || {}).code === 7, '시작한 파티에 로비 참가 → 결과 7 (이미 시작)');
  const hj = await conn('H2'); const ehj = await hj.enter('Human', 0, 2, code);
  await sleep(300);
  check(ehj && ehj.result === 0 && !hj.all.some(m => m.type === T.SC_PARTY_INFO && m.members.length > 0), '사람의 게임 입장 파티 참가는 무시(솔로)');
  b.drop(T.SC_PARTY_RESULT);
  b.send(new W(T.CS_PARTY_INVITE).u32(fs[0].me.id));
  check(((await b.wait(T.SC_PARTY_RESULT, () => true, 1000)) || {}).code === 4, '게임 안 초대 → 권한 없음(4) (v9: 파티는 로비에서만)');
  b.drop(T.SC_PARTY_POS);
  const pos = await b.wait(T.SC_PARTY_POS, m => m.list.length === 3, 2500);
  check(pos && pos.list.every(e => e.state === 0), `SC_PARTY_POS 3명, 상태 0(생존) → ${pos && pos.list.map(e => e.state)}`);

  console.log('== 파티원 관전 · 나가기');
  const killer = fs[0];
  await killer.walkTo(c.x - 8, c.z);
  c.drop(T.SC_SPECTATE);
  const dead = await killer.kill(c);
  check(dead !== null, 'C 사망 (빈사 감소 1000/초 설정)');
  check((await c.wait(T.SC_SPECTATE, () => true, 600)) === null, '살아있는 파티원이 있으면 자동 무작위 관전 안 함');
  c.send(new W(T.CS_SPECTATE).u32(killer.me.id));
  const s0 = await c.wait(T.SC_SPECTATE, () => true, 1000);
  check(s0 && s0.target === 0, '파티원이 아닌 대상 관전 요청 → 지금 대상(사망 지점) 유지');
  c.send(new W(T.CS_SPECTATE).u32(b.id));
  const s1 = await c.wait(T.SC_SPECTATE, () => true, 1000);
  check(s1 && s1.target === b.id, '파티원 B 관전');
  const dpos = await b.wait(T.SC_PARTY_POS, m => m.list.some(e => e.id === c.id && e.state === 2 && e.respawnAt > 0), 2000);
  check(dpos !== null, 'SC_PARTY_POS: 사망한 파티원 상태 2 + 부활 시각');
  b.send(new W(T.CS_PARTY_LEAVE));
  const bl = await b.wait(T.SC_PARTY_INFO, m => m.members.length === 0, 1500);
  const s2 = await c.wait(T.SC_SPECTATE, () => true, 1500);
  check(bl && s2 && s2.target !== b.id, `B 나가기 → B 파티 없음, C는 B 관전에서 다른 대상으로 (${s2 && s2.target})`);

  console.log('== 코드 만료');
  for (const t of [b, c, y]) t.close();
  await sleep(2500);
  const late2 = await conn('L2'); late2.lobbyJoin('Late', code);
  check((await lres(late2) || {}).code === 1, '파티원이 모두 나가고 party_code_ttl_ms 뒤 코드 만료 → 결과 1');

  console.log(failures() ? `\n${failures()} FAILED` : '\nALL PASSED');
  process.exit(failures() ? 1 : 0);
})().catch(e => { console.error(e); process.exit(2); });
