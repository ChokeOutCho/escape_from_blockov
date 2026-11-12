// [테스트 전용] v8 진영전 시나리오 (game-spec 18장)
//  1) node war_test.js make war/war_map.bmp     : 테스트 맵(깃발 2개·부활 거점 1개) 생성
//  2) node war_test.js run <host> <port>         : test/war 설정으로 띄운 서버 (점령·인접·수비·고립·부활 거점·아군 사격)
//  3) node war_test.js win <host> <port>         : test/war_win 설정 (승리 → 결과 → 초기화)
'use strict';
const { T, W, Bot, check, sleep, writeBmp, failures } = require('./v8lib');

// 구역 번호 r = cy*10 + cx. 깃발: 구역 43(cx 3, cy 4) (598.5, 675.5), 구역 44(cx 4, cy 4) (608.5, 675.5). L 부활 거점: 구역 43 (590.5, 690.5)
const FLAG43 = { x: 598.5, z: 675.5 }, FLAG44 = { x: 608.5, z: 675.5 }, SPAWN43 = { x: 590.5, z: 690.5 };
function makeMap(out) {
  writeBmp(out, [{ x: 598, z: 675, c: 1 }, { x: 608, z: 675, c: 1 }, { x: 590, z: 690, c: 2 }]);
  console.log('wrote', out);
}

const owner = (bot) => { const t = bot.last(T.SC_TERRITORY); return t ? t.owner : null; };
// 영토 변화 대기: since(기본 = 마지막 clearTerr 시각) 이후에 받은 SC_TERRITORY만 본다
async function waitOwner(bot, r, team, ms) {
  const since = bot.terrSince || 0;
  return bot.wait(T.SC_TERRITORY, m => m.at >= since && m.owner[r] === team, ms);
}
function clearTerr(...bots) { const t = Date.now(); for (const x of bots) { x.drop(T.SC_TERRITORY); x.terrSince = t; } }
function capState(bot, r) { const m = bot.last(T.SC_CAPTURE_STATE, x => x.list.some(e => e.region === r)); return m ? m.list.find(e => e.region === r) : null; }

async function run(host, port) {
  console.log('== 입장 (진영·영토·지점)');
  const a = new Bot('A', host, port), b = new Bot('B', host, port), c = new Bot('C', host, port);
  await a.connect(); const ea = await a.enter('Alpha', 0);
  await b.connect(); const eb = await b.enter('Bravo', 1);
  await c.connect(); await c.enter('Charlie', 1);
  check(ea && ea.result === 0 && ea.len === 66 && ea.team === 0, `A 입장 진영 L (SC_ENTER_GAME 66B) team ${ea && ea.team}`);
  check(eb && eb.team === 1, 'B 진영 R');
  const t0 = a.last(T.SC_TERRITORY);
  check(t0 && t0.state === 0 && t0.owner.filter(o => o === 0).length === 50 && t0.owner[44] === 0 && t0.owner[45] === 1, '시작 영토 5:5 (cx 0~4 L)');
  const flags = a.all.filter(m => m.type === T.SC_WAR_POINTS && m.kind === 1).flatMap(m => m.list);
  const spawns = a.all.filter(m => m.type === T.SC_WAR_POINTS && m.kind === 2).flatMap(m => m.list);
  const f43 = flags.find(f => f.region === 43);
  check(flags.length === 80 && !flags.some(f => f.region % 10 === 0 || f.region % 10 === 9), `깃발 80개, 본진 없음 (${flags.length})`);
  check(f43 && Math.abs(f43.x - FLAG43.x) < 0.01 && Math.abs(f43.z - FLAG43.z) < 0.01, 'BMP 파랑 칸 → 구역 43 깃발 위치');
  const sp43 = spawns.findIndex(s => s.region === 43);
  check(sp43 >= 0 && spawns.filter(s => s.region % 10 === 0).length >= 3 && spawns.filter(s => s.region % 10 === 9).length >= 3,
    `부활 거점: BMP 초록 1개 + 본진 열마다 3개 이상 (${spawns.length})`);
  const tc = await a.wait(T.SC_TEAM_COUNT, m => m.l === 1 && m.r === 2, 2500);
  check(tc !== null, 'SC_TEAM_COUNT L 1 / R 2');

  console.log('== 인접 조건 (백도어 불가)');
  await b.walkTo(599, 675);
  b.capture(43);
  await sleep(700);
  const s43 = capState(a, 43);
  check(!s43 || s43.progress === 0, `R은 인접하지 않은 구역 43를 점령할 수 없음 (progress ${s43 && s43.progress})`);
  b.capture(43, 0);

  console.log('== 1명 점령 (10초 기준 → 테스트 2초)');
  await b.walkTo(607, 675);
  b.drop(T.SC_SCORE);
  clearTerr(a, b, c);
  const tStart = Date.now();
  b.capture(44);
  const flip = await waitOwner(a, 44, 1, 4000);
  const took = flip ? flip.at - tStart : -1;
  check(flip && took >= 1600 && took <= 2900, `B 혼자 구역 44 점령 ${took}ms (capture_base_ms 2000)`);
  await sleep(200);
  const bs = b.last(T.SC_SCORE);
  check(bs && bs.score >= 30, `점령 기여 10%당 +1(=10) + 완료 +20 → ${bs && bs.score}`);

  console.log('== 수비 (F로 막기·되돌리기·방치 감소)');
  await Promise.all([a.walkTo(599, 675), b.walkTo(599, 675), c.walkTo(599, 675)]);
  a.capture(43); b.capture(43);
  await sleep(800);
  let st = capState(a, 43);
  check(st && st.att === 1 && st.def === 1 && st.progress === 0, `공격 1 대 수비 1 → 정지 (att ${st && st.att} def ${st && st.def} p ${st && st.progress})`);
  a.capture(43, 0);
  await sleep(550);
  b.capture(43, 0);
  await sleep(250);
  const p1 = (capState(a, 43) || {}).progress || 0;
  await sleep(1000);
  const p2 = (capState(a, 43) || {}).progress || 0;
  check(p1 >= 15 && p2 < p1, `혼자 0.55초 → ${p1}%, 아무도 안 잡으면 감소 → ${p2}%`);
  a.capture(43);
  await sleep(1000);
  st = capState(a, 43);
  check(st && st.progress === 0, `수비 혼자 F → 되돌림 (${st && st.progress}%)`);
  a.capture(43, 0);

  console.log('== 2명 점령 (1.5배)');
  await sleep(200);
  clearTerr(a, b, c);
  const t2 = Date.now();
  b.capture(43); c.capture(43);
  const flip2 = await waitOwner(a, 43, 1, 3000);
  const took2 = flip2 ? flip2.at - t2 : -1;
  check(flip2 && took2 <= 1750, `B+C 구역 43 점령 ${took2}ms (≈1333)`);

  console.log('== 고립 영토 (취소·넘어감)');
  b.capture(43, 0); c.capture(43, 0);
  await a.walkTo(607, 675);
  clearTerr(a, b, c);
  a.capture(44);
  const back44 = await waitOwner(b, 44, 0, 3500);
  check(back44 !== null, 'A가 구역 44 탈환');
  await sleep(300);
  let iso = capState(b, 43);
  check(iso && (iso.flags & 1) && iso.iso > 0, '구역 43(R)가 본진과 끊김 → 고립 표시 + 넘어가는 시각');
  a.capture(44, 0);
  await Promise.all([b.walkTo(607, 675), c.walkTo(607, 675)]);
  clearTerr(a, b, c);
  b.capture(44); c.capture(44);
  const re44 = await waitOwner(a, 44, 1, 3000);
  await sleep(300);
  iso = capState(a, 43);
  check(re44 && iso && !(iso.flags & 1) && iso.iso === 0, '3초 안에 다시 연결 → 고립 취소');
  b.capture(44, 0); c.capture(44, 0);
  await sleep(150);
  clearTerr(a, b, c);
  a.capture(44);
  await waitOwner(b, 44, 0, 3500);
  a.capture(44, 0);
  const flip43 = await waitOwner(b, 43, 0, 4500);
  check(flip43 !== null, '고립 3초(isolate_flip_ms) 뒤 구역 43가 L로 넘어감');

  console.log('== 부활 거점');
  a.send(new W(T.CS_RESPAWN_SELECT).u8(sp43));
  await a.walkTo(607, 675);
  await sleep(300);
  await b.walkTo(600, 675);
  const d1 = await b.kill(a);
  check(d1 && d1.killer === b.id && d1.respawnAt > 0, 'A 사망 → SC_DEATH_INFO (처치자 B, 부활 시각)');
  // 사망 중 이동·사격은 무시 (킥 없음)
  a.move(a.x + 1, a.z, 0, 0); a.fire(a.x + 5, a.z);
  check((await a.wait(T.SC_KICK, () => true, 400)) === null && !a.closed, '사망 중 이동·사격 → 위반 없이 무시');
  const r1 = await a.wait(T.SC_RESPAWN, () => true, 3000);
  check(r1 && r1.spawn === sp43 && Math.hypot(r1.x - SPAWN43.x, r1.z - SPAWN43.z) <= 8.5 && r1.hp === 100,
    `고른 부활 거점(구역 43)에서 부활 (spawn ${r1 && r1.spawn}, ${r1 && r1.x.toFixed(1)},${r1 && r1.z.toFixed(1)})`);
  // 상대가 구역 43 게이지를 올리면 30초(테스트 3초) 부활 차단
  await Promise.all([b.walkTo(607, 675), c.walkTo(607, 675)]);
  clearTerr(a, b, c);
  b.capture(44); c.capture(44);
  await waitOwner(a, 44, 1, 3000);
  b.capture(44, 0); c.capture(44, 0);
  await b.walkTo(599, 675);
  b.capture(43);
  await sleep(400);
  b.capture(43, 0);
  await sleep(300);
  const blk = capState(a, 43);
  check(blk && (blk.flags & 2) && blk.unblock > 0, '상대가 게이지를 올림 → 부활 차단 표시 + 풀리는 시각');
  await b.walkTo(Math.min(a.x + 15, 610), a.z);
  const d2 = await b.kill(a);
  const r2 = d2 && await a.wait(T.SC_RESPAWN, () => true, 3000);
  check(r2 && r2.spawn === 255, `차단된 거점 대신 기본 위치(테스트 섹터)에서 부활 (spawn ${r2 && r2.spawn})`);

  console.log('== 아군 사격 없음');
  const d = new Bot('D', host, port); await d.connect(); await d.enter('Delta', 0);
  await sleep(300);
  const s = a.fire(d.x, d.z);
  await sleep(Math.min(1500, s.dist / 100 * 1000) + 20);
  a.hit(s, d);
  check((await d.wait(T.SC_DAMAGE, () => true, 600)) === null, '같은 진영 명중 보고 → 피해 없음');
  check((await a.wait(T.SC_KICK, () => true, 200)) === null, '아군 명중 보고는 위반으로 세지 않음');
  const rk = a.last(T.SC_RANK);
  check(rk && rk.list.length > 0 && rk.list[0].id === b.id && rk.list[0].team === 1, '랭킹 항목에 진영 (B, R)');
  [a, b, c, d].forEach(x => x.close());
}

async function win(host, port) {
  console.log('== 승리 → 결과 → 초기화');
  const a = new Bot('A', host, port), b = new Bot('B', host, port);
  await a.connect(); await a.enter('Alpha', 0);
  await b.connect(); await b.enter('Bravo', 1);
  const t0 = a.last(T.SC_TERRITORY);
  check(t0 && t0.owner[48] === 1 && t0.owner[47] === 0 && t0.owner[58] === 0, 'test_territory: 구역 48만 R (cx 8의 나머지는 L)');
  a.capture(48);
  const res = await b.wait(T.SC_WAR_RESULT, () => true, 4000);
  check(res && res.winner === 0 && res.mvpL === a.id, `L 승리 (cx 8 전부) → SC_WAR_RESULT, MVP L = A (${res && res.mvpL})`);
  const ts = b.last(T.SC_TERRITORY);
  check(ts && ts.state === 1 && ts.winner === 0, '영토 상태 = 결과');
  b.drop(T.SC_FIRE);
  a.fire(b.x + 1, b.z);
  check((await b.wait(T.SC_FIRE, () => true, 400)) === null, '결과 표시 중 사격 무시');
  const reset = await a.wait(T.SC_WAR_RESET, () => true, 3500);
  check(reset && reset.warId === 2, `war_result_ms 뒤 SC_WAR_RESET (war ${reset && reset.warId})`);
  const t1 = await a.wait(T.SC_TERRITORY, m => m.state === 0, 1000);
  check(t1 && t1.owner[48] === 1, '영토 초기화 (상태 진행)');
  const rs = await a.wait(T.SC_RESPAWN, () => true, 1000);
  const sc = await a.wait(T.SC_SCORE, m => m.score === 0, 1000);
  check(rs && sc, '전원 부활 + 점수 0');
  a.close(); b.close();
}

const [mode, ...rest] = process.argv.slice(2);
(async () => {
  if (mode === 'make') return makeMap(rest[0]);
  if (mode === 'run') await run(rest[0] || '127.0.0.1', +(rest[1] || 10505));
  else if (mode === 'win') await win(rest[0] || '127.0.0.1', +(rest[1] || 10508));
  else { console.log('usage: make <out.bmp> | run <host> <port> | win <host> <port>'); return; }
  console.log(failures() ? `\n${failures()} FAILED` : '\nALL PASSED');
  process.exit(failures() ? 1 : 0);
})().catch(e => { console.error(e); process.exit(2); });
