// [테스트 전용] v17 프로토콜: 무기군·체력 300·바닥 아이템·악세서리·상태 이상·소모품 (game-spec 33장) — test/v20 (남극 맵, 기본 빌드, 포트 10523)
//  생존전 3명이 한 판: 떨어져서 줍고, 끼우고, 버리고, 서로 쏜다. 무기·아이템·확률 표는 실제 게임 것(../../*.txt)
// 사용: node v20_test.js [host] [port]
'use strict';
const fs = require('fs'), path = require('path');
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1', PORT = +(process.argv[3] || 10523);
const rows = f => fs.readFileSync(path.join(__dirname, '..', f), 'latin1').split(/\r?\n/).map(l => l.split('#')[0].trim()).filter(Boolean).map(l => l.split(/\s+/));
const WP = {}, IT = {};
for (const r of rows('weapons.txt')) WP[+r[0]] = { id: +r[0], name: r[1], dmg: +r[2], range: +r[3], iv: +r[5], pellets: +r[10], jitter: +r[12], slot: +r[14], spin: +r[16], kind: +r[17], cls: +r[20] };
for (const r of rows('items.txt')) IT[+r[0]] = { id: +r[0], name: r[1], cat: +r[2], stack: +r[3], level: +r[4], v1: +r[5], v2: +r[6] };
const byName = n => Object.values(IT).find(d => d.name === n).id;
const EQ = e => 0x40 + e, ACC = (e, k) => 0x60 + e * 4 + k, INV_ANY = 0x3f, AUTO = 0xff, GROUND = 0xfc;

(async () => {
  console.log('== 무기 표');
  const guns = Object.values(WP).filter(w => w.slot !== 5);
  check(guns.length === 18 && [1, 2, 3, 4, 5, 6].every(c => guns.filter(w => w.cls === c).length === 3), '무기군 6 x 3종 = 18종');
  check(guns.every(w => w.range === 60 && w.spin === 0), '사거리 모두 60m, 예열 없음');
  for (const o of [0, 100, 110]) {
    check(WP[4 + o].dmg === WP[5 + o].dmg && WP[4 + o].iv * 2 === WP[5 + o].iv, `기관총 = 소총 피해, 쿨타임 절반 (${WP[4 + o].name})`);
    const r = (WP[1 + o].dmg / WP[1 + o].iv) / (WP[5 + o].dmg / WP[5 + o].iv);
    check(r > 1.02 && r < 1.15, `권총 DPS = 소총의 ${(r * 100).toFixed(0)}% (${WP[1 + o].name})`);
  }

  const a = new Bot('A', HOST, PORT), b = new Bot('B', HOST, PORT), c = new Bot('C', HOST, PORT);
  const all = [a, b, c];
  for (const x of all) { await x.connect(); const e = await x.enter('T' + x.label, 0, 0, '', '', 1); check(e && e.result === 0 && e.hp === 300, `${x.label} 생존전 입장, 체력 ${e && e.hp}`); }
  const defs = a.all.filter(m => m.type === T.SC_WEAPON_DEFS).length, idefs = a.all.filter(m => m.type === T.SC_ITEM_DEFS).reduce((s, m) => s + (m.len - 3) / 8, 0);
  check(defs === 2 && idefs === Object.keys(IT).length, `무기 표 2묶음, 아이템 표 ${idefs}개`);
  const bs = await a.wait(T.SC_BR_START, () => true, 5000);
  check(!!bs, '판 시작');
  const ground = x => { const g = new Map(); for (const m of x.all) { if (m.type === T.SC_GROUND_CREATE) for (const i of m.list) g.set(i.id, i); if (m.type === T.SC_GROUND_DELETE) { if (!m.ids.length) g.clear(); for (const i of m.ids) g.delete(i); } } return g; };
  while (a.serverNow() < bs.start + 1000) await sleep(20);
  // 세 명이 같은 곳에 떨어지게 거의 동시에
  for (const x of all) x.send(new W(T.CS_BR_DROP));
  for (const x of all) { const l = await x.wait(T.SC_BR_LAND, m => m.id === x.id, 3000); check(!!l, `${x.label} 착지`); if (l) { x.x = l.x; x.z = l.z; x.y = l.y; } }
  await sleep(500);
  const inv = x => x.all.filter(m => m.type === T.SC_INVENTORY).pop();
  const move = (x, from, to, n = 0) => x.send(new W(T.CS_ITEM_MOVE).u8(from).u8(to).u8(n).u32(0));
  const pos = (x, px, pz, v = 0) => { x.x = px; x.z = pz; x.send(new W(T.CS_MOVE).f(px).f(pz).f(v).f(0).f(0).u16(++x.moveSeq).u32(x.serverNow() >>> 0)); };

  console.log('== 바닥 아이템');
  const g0 = ground(a);
  check(g0.size > 0, `시야 안 바닥 아이템 ${g0.size}개`);
  const cats = new Set([...g0.values()].map(i => IT[i.item] && IT[i.item].cat)); check(!cats.has(undefined), `모두 아이템 표에 있음 (종류 ${[...cats].sort()})`);
  check([...g0.values()].every(i => Math.hypot(i.x - a.x, i.z - a.z) < 260), '시야(3x3 섹터) 안');
  const near = [...g0.values()].map(i => ({ ...i, d: Math.hypot(i.x - a.x, i.z - a.z) })).sort((p, q) => p.d - q.d);
  const far = near.find(i => i.d > 6);
  if (far) { a.send(new W(T.CS_PICKUP).u32(far.id)); await sleep(150); check(ground(a).has(far.id), '먼 아이템은 못 줍는다'); }

  // 시험용 물건은 서버 시작 장비로 받을 수 없으니, 가장 가까운 것을 걸어가서 하나 줍는다
  let picked = null;
  for (const t of near.slice(0, 6)) {
    let ok = true;
    for (let i = 0; i < 400; i++) {
      const dx = t.x - a.x, dz = t.z - a.z, d = Math.hypot(dx, dz); if (d <= 1.5) break;
      const s = Math.min(0.45, d), nx = a.x + dx / d * s, nz = a.z + dz / d * s;
      a.drop(T.SC_CORRECT); a.x = nx; a.z = nz;
      a.send(new W(T.CS_MOVE).f(nx).f(nz).f(dx / d * 4.5).f(dz / d * 4.5).f(0).u16(++a.moveSeq).u32(a.serverNow() >>> 0));
      await sleep(95);
      if (a.msgs.some(m => m.type === T.SC_CORRECT)) { ok = false; break; }
    }
    if (!ok) { await sleep(300); continue; }
    pos(a, a.x, a.z); await sleep(100);
    const before = JSON.stringify([inv(a).equip, inv(a).inv]);
    a.send(new W(T.CS_PICKUP).u32(t.id)); await sleep(200);
    check(!ground(a).has(t.id) && JSON.stringify([inv(a).equip, inv(a).inv]) !== before, `줍기: ${IT[t.item].name}`);
    check(!ground(b).has(t.id), '다른 사람 화면에서도 사라짐');
    picked = t; break;
  }
  check(!!picked, '걸어가서 하나 주움');

  console.log('== 버리기');
  const fish = inv(a).inv.find(s => s.id === 20);
  check(!!fish, `물고기로 시작 (${fish && fish.count}개)`);
  if (fish) {
    move(a, fish.slot, GROUND); await sleep(200);
    const d = [...ground(a).values()].find(i => i.item === 20 && Math.hypot(i.x - a.x, i.z - a.z) < 2 && !g0.has(i.id));
    check(!!d && d.count === fish.count, `버린 물고기 ${d && d.count}개가 발밑에`);
    if (d) { a.send(new W(T.CS_PICKUP).u32(d.id)); await sleep(200); check(inv(a).bandages === fish.count, '다시 주움'); }
  }
  const pistol = inv(a).equip[1].id; move(a, EQ(1), GROUND); await sleep(150);
  check(inv(a).equip[1].id === pistol, '권총은 버릴 수 없음');
  for (const x of all) x.close();
  console.log(failures() ? `FAILURES: ${failures()}` : 'ALL PASS');
  process.exit(failures() ? 1 : 0);
})().catch(e => { console.error(e); process.exit(2); });
