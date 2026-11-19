// [테스트 전용] v9 진영전 시나리오 (game-spec 18장)
//  1) node war_test.js make war/war_map.bmp     : 테스트 맵(깃발 3개·부활 거점 1개) 생성
//  2) node war_test.js run <host> <port>         : test/war 설정으로 띄운 서버 (영역 점령·인접·수비·중립·고립·부활 거점·관전·아군 사격)
//  3) node war_test.js win <host> <port>         : test/war_win 설정 (승리 → 결과 → 초기화)
'use strict';
const { T, W, Bot, check, sleep, writeBmp, failures } = require('./v8lib');

// 구역 r = cy*7 + cx (7열 x 5행, 120m, v0.20). test/war의 test_territory:
//   cy0 LLLNRRR / cy1 LLLLLRR / cy2 LLLLLRR / cy3 LLLNRRR / cy4 LLLNRRR  → 구역 17(cx3,cy2)·18(cx4,cy2) L, 24(cx3,cy3) 중립, 19 R
// 깃발: 17 (470.5, 350.5), 18 (490.5, 350.5), 24 (470.5, 375.5). L 부활 거점: 구역 17 (460.5, 330.5). 테스트 스폰 섹터 (12, 8) 중심 (500, 340)  (v0.20: 섹터 40m)
const F17 = { x: 470.5, z: 350.5 }, F18 = { x: 490.5, z: 350.5 }, F24 = { x: 470.5, z: 375.5 }, SPAWN17 = { x: 460.5, z: 330.5 };
const PARK = { x: 505, z: 330 };      // 어느 점령 영역(반지름 6m)에도 들지 않는 대기 자리
const OUT17 = { x: 478.5, z: 345.5 }, OUT17A = { x: 461.5, z: 347.5 }, OUT17C = { x: 479.5, z: 354.5 };    // 각 영역 바로 바깥
const OUT18 = { x: 490.5, z: 341.5 }, WAIT24 = { x: 479.5, z: 378.5 };
function makeMap(out) {
  writeBmp(out, [{ x: 470, z: 350, c: 1 }, { x: 490, z: 350, c: 1 }, { x: 470, z: 375, c: 1 }, { x: 460, z: 330, c: 2 }]);
  console.log('wrote', out);
}

// 영토 변화 대기: since(기본 = 마지막 clearTerr 시각) 이후에 받은 SC_TERRITORY만 본다
async function waitOwner(bot, r, team, ms) {
  const since = bot.terrSince || 0;
  return bot.wait(T.SC_TERRITORY, m => m.at >= since && m.owner[r] === team, ms);
}
function clearTerr(...bots) { const t = Date.now(); for (const x of bots) { x.drop(T.SC_TERRITORY); x.terrSince = t; } }
function capState(bot, r) { const m = bot.last(T.SC_CAPTURE_STATE, x => x.list.some(e => e.region === r)); return m ? m.list.find(e => e.region === r) : null; }
const into = (bot, f, dx = 0, dz = 0) => bot.walkTo(f.x + dx, f.z + dz);
const park = (...bots) => Promise.all(bots.map((b, i) => b.walkTo(PARK.x + i * 2, PARK.z)));

async function run(host, port) {
  console.log('== 입장 (진영·영토·지점)');
  const a = new Bot('A', host, port), b = new Bot('B', host, port), c = new Bot('C', host, port);
  await a.connect(); const ea = await a.enter('Alpha', 0);
  await b.connect(); const eb = await b.enter('Bravo', 1);
  await c.connect(); await c.enter('Charlie', 1);
  check(ea && ea.result === 0 && ea.len === 66 && ea.team === 0, `A 입장 진영 L (SC_ENTER_GAME 66B) team ${ea && ea.team}`);
  check(eb && eb.team === 1, 'B 진영 R');
  const t0 = a.last(T.SC_TERRITORY);
  const cnt = (o, v) => o.filter(x => x === v).length;
  check(t0 && t0.owner.length === 35 && cnt(t0.owner, 0) === 19 && cnt(t0.owner, 2) === 3 && t0.owner[17] === 0 && t0.owner[24] === 2 && t0.owner[19] === 1,
    `영토 35구역: L 19 · 중립 3 · R 13 (test_territory) → ${t0 && [cnt(t0.owner, 0), cnt(t0.owner, 2), cnt(t0.owner, 1)]}`);
  const flags = a.all.filter(m => m.type === T.SC_WAR_POINTS && m.kind === 1).flatMap(m => m.list);
  const spawns = a.all.filter(m => m.type === T.SC_WAR_POINTS && m.kind === 2).flatMap(m => m.list);
  const f17 = flags.find(f => f.region === 17);
  check(flags.length === 25 && !flags.some(f => f.region % 7 === 0 || f.region % 7 === 6), `깃발 25개, 본진 없음 (${flags.length})`);
  check(f17 && Math.abs(f17.x - F17.x) < 0.01 && Math.abs(f17.z - F17.z) < 0.01, 'BMP 파랑 칸 → 구역 17 깃발 위치');
  const sp17 = spawns.findIndex(s => s.region === 17);
  check(sp17 >= 0 && spawns.filter(s => s.region % 7 === 0).length >= 3 && spawns.filter(s => s.region % 7 === 6).length >= 3,
    `부활 거점: BMP 초록 1개 + 본진 열마다 3개 이상 (${spawns.length})`);
  const tc = await a.wait(T.SC_TEAM_COUNT, m => m.l === 1 && m.r === 2, 2500);
  check(tc !== null, 'SC_TEAM_COUNT L 1 / R 2');

  console.log('== 인접 조건 (백도어 불가)');
  await into(b, F17);
  await sleep(700);
  const s17 = capState(a, 17);
  check(!s17 || s17.progress === 0, `R은 인접하지 않은 구역 17에 서 있어도 점령 못 함 (progress ${s17 && s17.progress})`);

  console.log('== 영역 점령 (반지름 6m, F 없이 서 있기만)');
  await park(b);                                // 영역 18을 지나가지 않게 동쪽에서 접근
  await into(b, F18, 6.6, 0);
  await sleep(600);
  const out18 = capState(a, 18);
  check(!out18 || out18.progress === 0, `깃발에서 6.6m → 영역 밖, 게이지 없음 (${out18 && out18.progress})`);
  b.drop(T.SC_SCORE);
  clearTerr(a, b, c);
  await into(b, F18, 5.0, 0);
  const tStart = Date.now();
  const flip = await waitOwner(a, 18, 1, 4000);
  const took = flip ? flip.at - tStart : -1;
  check(flip && took >= 1600 && took <= 2900, `B 혼자 5m 안에 서서 구역 18 점령 ${took}ms (capture_base_ms 2000)`);
  await sleep(200);
  const bs = b.last(T.SC_SCORE);
  check(bs && bs.score >= 30, `점령 기여 10%당 +1(=10) + 완료 +20 → ${bs && bs.score}`);

  console.log('== 수비 (서 있기만 해도 막기·되돌리기·방치 감소)');
  await park(b);
  await Promise.all([into(a, F17, -2, 0), into(b, F17, 2, 0)]);
  await sleep(800);
  let st = capState(a, 17);
  check(st && st.att === 1 && st.def === 1 && st.progress === 0, `공격 1 대 수비 1 → 정지 (att ${st && st.att} def ${st && st.def} p ${st && st.progress})`);
  await a.walkTo(OUT17A.x, OUT17A.z);           // A 영역 밖으로 → B 혼자
  await sleep(300);
  await b.walkTo(OUT17.x, OUT17.z);             // B도 나감 → 방치
  await sleep(150);
  const p1 = (capState(a, 17) || {}).progress || 0;
  await sleep(1000);
  const p2 = (capState(a, 17) || {}).progress || 0;
  check(p1 >= 15 && p2 < p1, `B 혼자 → ${p1}%, 아무도 없으면 감소 → ${p2}%`);
  await into(a, F17);
  await sleep(1500);
  st = capState(a, 17);
  check(st && st.progress === 0, `수비 A 혼자 서 있음 → 되돌림 (${st && st.progress}%)`);
  await a.walkTo(SPAWN17.x, SPAWN17.z);

  console.log('== 2명 점령 (1.5배)');
  await c.walkTo(OUT17C.x, OUT17C.z);           // B·C 영역 바로 바깥에서 같이 들어간다
  clearTerr(a, b, c);
  const t2 = Date.now();
  await Promise.all([into(b, F17, 1, 0), into(c, F17, -1, 0)]);
  const flip2 = await waitOwner(a, 17, 1, 3000);
  const took2 = flip2 ? flip2.at - t2 : -1;
  check(flip2 && took2 >= 900 && took2 <= 2000, `B+C 구역 17 점령 ${took2}ms (영역까지 걷는 시간 + ≈1333)`);

  console.log('== 고립 영토 (취소·넘어감)');
  await park(b, c);
  clearTerr(a, b, c);
  await into(a, F18);
  const back18 = await waitOwner(b, 18, 0, 3500);
  check(back18 !== null, 'A가 구역 18 탈환 (구역 11이 L이라 인접)');
  await sleep(300);
  let iso = capState(b, 17);
  check(iso && (iso.flags & 1) && iso.iso > 0, '구역 17(R)이 본진과 끊김 → 고립 표시 + 넘어가는 시각');
  await a.walkTo(OUT18.x, OUT18.z);
  clearTerr(a, b, c);
  await Promise.all([into(b, F18, 1, 0), into(c, F18, -1, 0)]);
  const re18 = await waitOwner(a, 18, 1, 3000);
  await sleep(300);
  iso = capState(a, 17);
  check(re18 && iso && !(iso.flags & 1) && iso.iso === 0, 'isolate_flip_ms(6초) 안에 다시 연결 → 고립 취소');
  await park(b, c);
  clearTerr(a, b, c);
  await into(a, F18);
  await waitOwner(b, 18, 0, 3500);
  await a.walkTo(OUT18.x, OUT18.z);
  const flip17 = await waitOwner(b, 17, 0, 8000);
  check(flip17 !== null, '고립 6초(isolate_flip_ms) 뒤 구역 17이 L로 넘어감');

  console.log('== 중립 구역 (먼저 올린 진영 · 맞서면 정지 · 되돌린 뒤 반대 진영)');
  await b.walkTo(WAIT24.x, WAIT24.z);
  await into(a, F24);
  await sleep(600);
  let n24 = capState(b, 24);
  check(n24 && n24.progress > 0 && !(n24.flags & 4) && n24.att === 1, `A(L) 혼자 → L 쪽 게이지 ${n24 && n24.progress}% (flags ${n24 && n24.flags})`);
  await into(b, F24, 2, 0);
  await sleep(700);
  const n24a = capState(b, 24);
  await sleep(500);
  const n24b = capState(b, 24);
  check(n24a && n24b && n24a.progress === n24b.progress && n24b.att === 1 && n24b.def === 1, `L 1 대 R 1 → 정지 (${n24b && n24b.progress}%)`);
  clearTerr(a, b, c);      // 점령은 B 혼자가 된 뒤에만 일어난다 (먼저 비워야 놓치지 않는다)
  await a.walkTo(SPAWN17.x, SPAWN17.z);
  const rside = await b.wait(T.SC_CAPTURE_STATE, m => m.list.some(e => e.region === 24 && (e.flags & 4) && e.progress > 0), 3000);
  check(rside !== null, 'B 혼자 → L 게이지를 0까지 내린 뒤 R 쪽으로 오름 (flags bit2)');
  const n24own = await waitOwner(a, 24, 1, 3500);
  check(n24own !== null, '중립 구역 24 → R 점령 (중립도 같은 점령 시간)');
  await park(b);

  console.log('== 부활 거점 · 무작위 관전');
  a.send(new W(T.CS_RESPAWN_SELECT).u8(sp17));
  await a.walkTo(SPAWN17.x + 10, SPAWN17.z);
  await sleep(300);
  await b.walkTo(SPAWN17.x + 20, SPAWN17.z);
  a.drop(T.SC_SPECTATE);
  const d1 = await b.kill(a);
  check(d1 && d1.killer === b.id && d1.respawnAt > 0, 'A 사망 → SC_DEATH_INFO (처치자 B, 부활 시각)');
  const spec = await a.wait(T.SC_SPECTATE, () => true, 800);
  check(spec && spec.target === b.id, `파티 없이 사망 → 교전 중인 플레이어 자동 관전 (B, 최근 사격) → ${spec && spec.target}`);
  a.send(new W(T.CS_SPECTATE).u32(0xFFFFFFFF));
  const spec2 = await a.wait(T.SC_SPECTATE, () => true, 800);
  check(spec2 && spec2.target === c.id, `다음 대상 요청 → 교전 중인 다른 플레이어가 없으면 살아있는 다른 플레이어 (C) → ${spec2 && spec2.target}`);
  // 사망 중 이동·사격은 무시 (킥 없음)
  a.move(a.x + 1, a.z, 0, 0); a.fire(a.x + 5, a.z);
  check((await a.wait(T.SC_KICK, () => true, 400)) === null && !a.closed, '사망 중 이동·사격 → 위반 없이 무시');
  const r1 = await a.wait(T.SC_RESPAWN, () => true, 3000);
  check(r1 && r1.spawn === sp17 && Math.hypot(r1.x - SPAWN17.x, r1.z - SPAWN17.z) <= 8.5 && r1.hp === 100,
    `고른 부활 거점(구역 17)에서 부활 (spawn ${r1 && r1.spawn}, ${r1 && r1.x.toFixed(1)},${r1 && r1.z.toFixed(1)})`);
  // 상대가 구역 17 게이지를 올리면 부활 차단 (spawn_block_ms)
  clearTerr(a, b, c);
  await Promise.all([into(b, F18, 1, 0), into(c, F18, -1, 0)]);
  await waitOwner(a, 18, 1, 3000);
  await park(c);
  await into(b, F17, 0, 2);
  await sleep(400);
  await park(b);
  await sleep(300);
  const blk = capState(a, 17);
  check(blk && (blk.flags & 2) && blk.unblock > 0, '상대가 게이지를 올림 → 부활 차단 표시 + 풀리는 시각');
  await a.walkTo(SPAWN17.x + 10, SPAWN17.z);
  await b.walkTo(SPAWN17.x + 22, SPAWN17.z);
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
  console.log('== 승리 (상대 본진 옆 열 구역 하나) → 결과 → 초기화');
  const a = new Bot('A', host, port), b = new Bot('B', host, port);
  await a.connect(); await a.enter('Alpha', 0);
  await b.connect(); await b.enter('Bravo', 1);
  const t0 = a.last(T.SC_TERRITORY);
  check(t0 && t0.owner[18] === 0 && t0.owner[19] === 1 && t0.owner[26] === 1, 'test_territory: 구역 18 L, 19(cx 5) R');
  const flags = a.all.filter(m => m.type === T.SC_WAR_POINTS && m.kind === 1).flatMap(m => m.list);
  const f19 = flags.find(f => f.region === 19);
  await a.walkTo(f19.x, f19.z);
  const res = await b.wait(T.SC_WAR_RESULT, () => true, 4000);
  check(res && res.winner === 0 && res.mvpL === a.id, `L이 cx 5 구역 하나(19) 점령 → 승리 SC_WAR_RESULT, MVP L = A (${res && res.mvpL})`);
  const ts = b.last(T.SC_TERRITORY);
  check(ts && ts.state === 1 && ts.winner === 0, '영토 상태 = 결과');
  b.drop(T.SC_FIRE);
  a.fire(b.x + 1, b.z);
  check((await b.wait(T.SC_FIRE, () => true, 400)) === null, '결과 표시 중 사격 무시');
  const reset = await a.wait(T.SC_WAR_RESET, () => true, 3500);
  check(reset && reset.warId === 2, `war_result_ms 뒤 SC_WAR_RESET (war ${reset && reset.warId})`);
  const t1 = await a.wait(T.SC_TERRITORY, m => m.state === 0, 1000);
  check(t1 && t1.owner[19] === 1, '영토 초기화 (상태 진행)');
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
