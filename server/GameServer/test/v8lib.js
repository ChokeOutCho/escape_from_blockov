// [테스트 전용] v8(진영전·파티) 테스트 공용: 패킷 쓰기/파싱, 봇 (Node.js, 의존성 없음)
'use strict';
const REGIONS = +(process.env.BLOCKOV_REGIONS || 13);      // 거점 수 (WarMapData::Count): 옛 테스트는 v11 맵 13, 남극 맵(v18_test)은 15
const net = require('net');

const T = {
  CS_ENTER_GAME: 3000, CS_MOVE: 3001, CS_FIRE: 3002, CS_HIT_REPORT: 3003, CS_PING: 3004, CS_HEARTBEAT: 3005,
  CS_ROLL: 3006, CS_SWITCH: 3007, CS_BANDAGE: 3008, CS_OPEN: 3009, CS_TAKE: 3010,
  CS_CAPTURE: 3011, CS_RESPAWN_SELECT: 3012, CS_SPECTATE: 3013, CS_PARTY_CREATE: 3014, CS_PARTY_INVITE: 3015,
  CS_PARTY_REPLY: 3016, CS_PARTY_LEAVE: 3017, CS_PARTY_KICK: 3018,
  CS_REVIVE: 3019, CS_TEAM_COUNT_REQ: 3020, CS_LOBBY_CREATE: 3021, CS_LOBBY_JOIN: 3022, CS_LOBBY_KICK: 3023, CS_LOBBY_BOT: 3024,
  CS_LOBBY_START: 3025, CS_LOBBY_LEAVE: 3026,
  SC_ENTER_GAME: 3100, SC_WEAPON_DEFS: 3101, SC_CREATE: 3102, SC_DELETE: 3103, SC_MOVE: 3104, SC_CORRECT: 3105, SC_JUMP: 3147, CS_JUMP: 3030, CS_LOB: 3031, SC_LOB: 3148, SC_EXPLOSION: 3149, SC_KNOCKBACK: 3150, CS_RELOAD: 3027,
  SC_FIRE: 3106, SC_DAMAGE: 3107, SC_DIE: 3108, SC_SCORE: 3110, SC_RANK: 3111, SC_KICK: 3112, SC_PONG: 3113,
  SC_PLAYER_COUNT: 3114, SC_INVENTORY: 3115, SC_ROLL: 3116, SC_HP: 3117, SC_C_CREATE: 3118, SC_C_DELETE: 3119, SC_AIRDROP: 3121,
  SC_COVER_STATE: 3123, SC_FORECAST: 3124,
  SC_TERRITORY: 3125, SC_CAPTURE_STATE: 3126, SC_DEATH_INFO: 3127, SC_RESPAWN: 3128, SC_WAR_RESULT: 3129, SC_WAR_RESET: 3130,
  SC_PARTY_INFO: 3131, SC_PARTY_POS: 3132, SC_PARTY_INVITE: 3133, SC_PARTY_RESULT: 3134, SC_SPECTATE: 3135,
  SC_TEAM_COUNT: 3136, SC_WAR_POINTS: 3137,
  SC_PLAYER_DOWN: 3138, SC_REVIVE: 3139, SC_LOBBY_INFO: 3140, SC_LOBBY_RESULT: 3141, SC_DUMMY_REQUEST: 3142,
  // v14 생존전 (26장)
  CS_BR_DROP: 3032, CS_DUMMY_HUB: 3033, SC_BR_STATE: 3152, SC_BR_START: 3153, SC_BR_DROP: 3154, SC_BR_LAND: 3155, SC_ZONE: 3156, SC_BR_RESULT: 3157, SC_BR_FILL_REQUEST: 3158,
  // v17 (33장)
  CS_ITEM_MOVE: 3034, CS_PICKUP: 3035, CS_USE_ITEM: 3036, SC_ITEM_DEFS: 3159, SC_GROUND_CREATE: 3162, SC_GROUND_DELETE: 3163, SC_STATUS: 3164,
};
const NAMES = Object.fromEntries(Object.entries(T).map(([k, v]) => [v, k]));

let failures = 0;
function check(cond, msg) { console.log(`${cond ? '  ok  ' : '  FAIL'} ${msg}`); if (!cond) failures++; }
const sleep = (ms) => new Promise(r => setTimeout(r, ms));
const region = (x, z) => Math.floor(Math.floor(z / 40) / 3) * 7 + Math.floor(Math.floor(x / 40) / 3);   // v0.20: 섹터 40m, 7열 x 5행

class W {
  constructor(type) { this.b = Buffer.alloc(600); this.o = 0; this.u16(type); }
  u8(v) { this.b.writeUInt8(v & 0xff, this.o); this.o += 1; return this; }
  u16(v) { this.b.writeUInt16LE(v & 0xffff, this.o); this.o += 2; return this; }
  u32(v) { this.b.writeUInt32LE(v >>> 0, this.o); this.o += 4; return this; }
  f(v) { this.b.writeFloatLE(v, this.o); this.o += 4; return this; }
  name(s) { for (let i = 0; i < 12; i++) this.u16(i < s.length ? s.charCodeAt(i) : 0); return this; }
  ascii(s, n) { for (let i = 0; i < n; i++) this.u8(i < s.length ? s.charCodeAt(i) : 0); return this; }
  packet() { const p = this.b.subarray(0, this.o); const h = Buffer.from([0x77, p.length & 0xff, p.length >> 8, 0, 0]); return Buffer.concat([h, p]); }
}
function readName(p, o) { let s = ''; for (let i = 0; i < 12; i++) { const c = p.readUInt16LE(o + i * 2); if (!c) break; s += String.fromCharCode(c); } return s; }

// v16 (game-spec 29장) SC_INVENTORY / SC_CONTAINER_CONTENTS 새 형식 → 예전 필드(special·bandages·grenades)도 채워 돌려준다
const BANDAGE_ID = 20;
function parseInv16(p) {
  const m = { equipped: p[2], capacity: p[3], equip: [], inv: [] };
  let o = 4;
  for (let e = 0; e < 8; e++) { m.equip.push({ id: p[o], count: p[o + 1], dur: p.readUInt16LE(o + 2), acc: [p[o + 4], p[o + 5], p[o + 6], p[o + 7]] }); o += 8; }
  const n = p[o++];
  for (let i = 0; i < n; i++) { m.inv.push({ slot: p[o], id: p[o + 1], count: p[o + 2], dur: p.readUInt16LE(o + 3) }); o += 5; }
  m.special = m.equip[0].id; m.dur = m.durability = m.equip[0].dur;
  m.bandages = m.inv.filter(s => s.id === BANDAGE_ID).reduce((a, s) => a + s.count, 0);
  m.throwId = m.equip[2].id;
  m.grenades = m.equip[2].count + (m.throwId ? m.inv.filter(s => s.id === m.throwId).reduce((a, s) => a + s.count, 0) : 0);
  m.vest = m.equip[3]; m.bag = m.equip[4];
  return m;
}
function parseContents16(p) {
  const m = { id: p.readUInt32LE(2), items: [] };
  for (let i = 0, o = 7; i < p[6]; i++, o += 4) m.items.push({ id: p[o], count: p[o + 1], dur: p.readUInt16LE(o + 2) });
  const gun = m.items.find(s => s.id >= 2 && s.id <= 6);
  m.special = gun ? gun.id : 0; m.durability = gun ? gun.dur : 0;
  m.bandages = m.items.filter(s => s.id === BANDAGE_ID).reduce((a, s) => a + s.count, 0);
  return m;
}

function parse(p) {
  const t = p.readUInt16LE(0); const m = { type: t, name: NAMES[t] || t, len: p.length };
  switch (t) {
    case T.SC_ENTER_GAME: Object.assign(m, { result: p[2], id: p.readUInt32LE(3), x: p.readFloatLE(8), z: p.readFloatLE(12), hp: p.readUInt16LE(16),
      server: p.readUInt32LE(29), team: p.length >= 66 ? p[65] : -1, floorHash: p.length >= 70 ? p.readUInt32LE(66) : null, mode: p.length >= 71 ? p[70] : -1 }); break;
    case T.SC_CREATE: m.list = []; for (let i = 0; i < p[2]; i++) { const o = 3 + i * 55;
      m.list.push({ id: p.readUInt32LE(o), x: p.readFloatLE(o + 28), z: p.readFloatLE(o + 32), hp: p.readUInt16LE(o + 48), flags: p[o + 53] }); } break;
    case T.SC_DELETE: m.ids = []; for (let i = 0; i < p[2]; i++) m.ids.push(p.readUInt32LE(3 + i * 4)); break;
    case T.SC_MOVE: Object.assign(m, { id: p.readUInt32LE(2), x: p.readFloatLE(6), z: p.readFloatLE(10), t: p.length >= 30 ? p.readUInt32LE(26) : null, y: p.length >= 31 ? p[30] / 10 : null }); break;   // v12 TimeMs, v13 Y
    case T.SC_JUMP: Object.assign(m, { id: p.readUInt32LE(2), t: p.readUInt32LE(6), y: p[10] / 10 }); break;   // v13
    case T.SC_INVENTORY: Object.assign(m, parseInv16(p)); break;     // v16
    case 3120: Object.assign(m, parseContents16(p)); break;          // v16 SC_CONTAINER_CONTENTS
    case T.SC_GROUND_CREATE: m.list = []; for (let i = 0; i < p[2]; i++) { const o = 3 + i * 14;
      m.list.push({ id: p.readUInt32LE(o), item: p[o + 4], count: p[o + 5], dur: p.readUInt16LE(o + 6), acc: [p[o + 8], p[o + 9]], x: p.readUInt16LE(o + 10) / 20, z: p.readUInt16LE(o + 12) / 20 }); } break;
    case T.SC_GROUND_DELETE: m.ids = []; for (let i = 0; i < p[2]; i++) m.ids.push(p.readUInt32LE(3 + i * 4)); break;
    case T.SC_STATUS: Object.assign(m, { burn: p[2], sticky: p[3], stickyMs: p.readUInt16LE(4), taser: p[6], taserMs: p.readUInt16LE(7) }); break;
    case T.SC_C_CREATE: m.list = []; for (let i = 0; i < p[2]; i++) { const o = 3 + i * 13; m.list.push({ id: p.readUInt32LE(o), ctype: p[o + 4], x: p.readFloatLE(o + 5), z: p.readFloatLE(o + 9) }); } break;
    case T.SC_C_DELETE: m.ids = []; for (let i = 0; i < p[2]; i++) m.ids.push(p.readUInt32LE(3 + i * 4)); break;
    case T.SC_LOB: Object.assign(m, { shooter: p.readUInt32LE(2), weapon: p[6], ox: p.readFloatLE(7), oz: p.readFloatLE(11), oy: p[15] / 10, tx: p.readFloatLE(16), tz: p.readFloatLE(20), ty: p[24] / 10, start: p.readUInt32LE(25), flight: p.readUInt16LE(29), fuse: p.readUInt16LE(31) }); break;
    case T.SC_EXPLOSION: Object.assign(m, { shooter: p.readUInt32LE(2), weapon: p[6], x: p.readFloatLE(7), z: p.readFloatLE(11), y: p[15] / 10, radius: p[16] / 10 }); break;
    case T.SC_KNOCKBACK: Object.assign(m, { id: p.readUInt32LE(2), sx: p.readFloatLE(6), sz: p.readFloatLE(10), ex: p.readFloatLE(14), ez: p.readFloatLE(18), t: p.readUInt32LE(22), dur: p.readUInt16LE(26), y: p[28] / 10 }); break;
    case T.SC_ROLL: Object.assign(m, { id: p.readUInt32LE(2), sx: p.readFloatLE(6), sz: p.readFloatLE(10), ex: p.readFloatLE(14), ez: p.readFloatLE(18), t: p.length >= 26 ? p.readUInt32LE(22) : null }); break;
    case T.SC_CORRECT: Object.assign(m, { x: p.readFloatLE(2), z: p.readFloatLE(6), seq: p.readUInt16LE(10) }); break;
    case T.SC_FIRE: Object.assign(m, { shooter: p.readUInt32LE(2), seq: p.readUInt32LE(6), weapon: p[10], slope: p.length >= 29 ? p.readInt8(28) : 0 }); break;   // v15 + Slope
    case T.SC_DAMAGE: Object.assign(m, { attacker: p.readUInt32LE(2), victim: p.readUInt32LE(6), seq: p.readUInt32LE(10), dmg: p.readUInt16LE(14), hp: p.readUInt16LE(16) }); break;
    case T.SC_DIE: Object.assign(m, { victim: p.readUInt32LE(2), killer: p.readUInt32LE(6) }); break;
    case T.SC_SCORE: Object.assign(m, { score: p.readUInt32LE(2), kills: p.readUInt16LE(6) }); break;
    case T.SC_RANK: m.list = []; for (let i = 0; i < p[2]; i++) { const o = 3 + i * 34; m.list.push({ rank: p[o], id: p.readUInt32LE(o + 1), score: p.readUInt32LE(o + 29), team: p[o + 33] }); } break;
    case T.SC_KICK: m.reason = p[2]; break;
    case T.SC_HP: Object.assign(m, { id: p.readUInt32LE(2), hp: p.readUInt16LE(6) }); break;
    case T.SC_PONG: Object.assign(m, { client: p.readUInt32LE(2), server: p.readUInt32LE(6) }); break;
    case T.SC_TERRITORY: { Object.assign(m, { state: p[2], winner: p[3], endMs: p.readUInt32LE(4) }); m.owner = [];
      // v11: 거점 13개 (v9~v10은 구역 35개), bit r = R, bit 56+r = 중립(2)
      for (let r = 0; r < REGIONS; r++) { const nb = 56 + r; m.owner.push((p[8 + (nb >> 3)] >> (nb & 7)) & 1 ? 2 : (p[8 + (r >> 3)] >> (r & 7)) & 1); } break; }
    case T.SC_CAPTURE_STATE: m.list = []; for (let i = 0; i < p[2]; i++) { const o = 3 + i * 12;
      m.list.push({ region: p[o], progress: p[o + 1], att: p[o + 2] >> 4, def: p[o + 2] & 15, flags: p[o + 3], iso: p.readUInt32LE(o + 4), unblock: p.readUInt32LE(o + 8) }); } break;
    case T.SC_DEATH_INFO: Object.assign(m, { killer: p.readUInt32LE(2), killerName: readName(p, 6), respawnAt: p.readUInt32LE(30) }); break;
    case T.SC_RESPAWN: Object.assign(m, { x: p.readFloatLE(2), z: p.readFloatLE(6), hp: p.readUInt16LE(10), spawn: p[12] }); break;
    case T.SC_WAR_RESULT: Object.assign(m, { winner: p[2], sec: p.readUInt32LE(3), mvpL: p.readUInt32LE(7), mvpR: p.readUInt32LE(39) }); break;
    case T.SC_WAR_RESET: m.warId = p.readUInt32LE(2); break;
    case T.SC_PARTY_INFO: { m.code = p.subarray(2, 8).toString('latin1').replace(/\0/g, ''); m.leader = p.readUInt32LE(8); m.members = [];
      for (let i = 0; i < p[12]; i++) { const o = 13 + i * 31; m.members.push({ id: p.readUInt32LE(o), name: readName(p, o + 4), hp: p.readUInt16LE(o + 28), alive: p[o + 30] }); } break; }
    case T.SC_PARTY_POS: m.list = []; for (let i = 0; i < p[2]; i++) { const o = 3 + i * 19;
      m.list.push({ id: p.readUInt32LE(o), x: p.readFloatLE(o + 4), z: p.readFloatLE(o + 8), hp: p.readUInt16LE(o + 12), respawnAt: p.readUInt32LE(o + 14), state: p[o + 18] }); } break;
    case T.SC_PLAYER_DOWN: Object.assign(m, { victim: p.readUInt32LE(2), attacker: p.readUInt32LE(6), downedHp: p.readUInt16LE(10), respawnAt: p.length >= 18 ? p.readUInt32LE(12) : 0, decay: p.length >= 18 ? p.readUInt16LE(16) / 100 : 0, len: p.length }); break;
    case T.SC_REVIVE: Object.assign(m, { target: p.readUInt32LE(2), reviver: p.readUInt32LE(6), state: p[10], endMs: p.readUInt32LE(11) }); break;
    case T.SC_LOBBY_INFO: { m.code = p.subarray(2, 8).toString('latin1').replace(/\0/g, ''); m.leader = p[8]; m.mySlot = p[9]; m.slots = [];
      for (let i = 0; i < 4; i++) { const o = 10 + i * 25; m.slots.push({ kind: p[o], name: readName(p, o + 1) }); } break; }
    case T.SC_LOBBY_RESULT: m.code = p[2]; break;
    case T.SC_BR_STATE: Object.assign(m, { phase: p[2], endMs: p.readUInt32LE(3), alive: p[7], total: p[8], humans: p[9], matchId: p.readUInt32LE(10) }); break;
    case T.SC_BR_START: Object.assign(m, { matchId: p.readUInt32LE(2), start: p.readUInt32LE(6), ax: p.readFloatLE(10), az: p.readFloatLE(14), bx: p.readFloatLE(18), bz: p.readFloatLE(22), speed: p.readFloatLE(26), fallMs: p.readUInt16LE(30), total: p[32] }); break;
    case T.SC_BR_DROP: Object.assign(m, { id: p.readUInt32LE(2), x: p.readFloatLE(6), z: p.readFloatLE(10), landAt: p.readUInt32LE(14) }); break;
    case T.SC_BR_LAND: Object.assign(m, { id: p.readUInt32LE(2), x: p.readFloatLE(6), z: p.readFloatLE(10), y: p[14] / 10 }); break;
    case T.SC_ZONE: Object.assign(m, { stage: p[2], cx: p.readFloatLE(3), cz: p.readFloatLE(7), cr: p.readFloatLE(11), nx: p.readFloatLE(15), nz: p.readFloatLE(19), nr: p.readFloatLE(23), shrinkStart: p.readUInt32LE(27), shrinkEnd: p.readUInt32LE(31), dps: p.readUInt16LE(35) / 10 }); break;
    case T.SC_BR_RESULT: Object.assign(m, { rank: p[2], total: p[3], kills: p.readUInt16LE(4), damage: p.readUInt32LE(6), surviveMs: p.readUInt32LE(10), killer: p.readUInt32LE(14), killerName: readName(p, 18) }); break;
    case T.SC_BR_FILL_REQUEST: Object.assign(m, { room: p[2], count: p[3] }); break;
    case T.SC_DUMMY_REQUEST: Object.assign(m, { code: p.subarray(2, 8).toString('latin1'), team: p[8], count: p[9] }); break;
    case T.SC_PARTY_INVITE: Object.assign(m, { inviter: p.readUInt32LE(2), inviterName: readName(p, 6) }); break;
    case T.SC_PARTY_RESULT: m.code = p[2]; break;
    case T.SC_SPECTATE: m.target = p.readUInt32LE(2); break;
    case T.SC_TEAM_COUNT: Object.assign(m, { l: p.readUInt16LE(2), r: p.readUInt16LE(4) }); break;
    case T.SC_WAR_POINTS: { Object.assign(m, { kind: p[2], start: p[3] }); m.list = [];
      for (let i = 0; i < p[4]; i++) { const o = 5 + i * 9; m.list.push({ region: p[o], x: p.readFloatLE(o + 1), z: p.readFloatLE(o + 5) }); } break; }
  }
  return m;
}

class Bot {
  constructor(label, host, port) { this.label = label; this.host = host; this.port = port; this.msgs = []; this.all = []; this.buf = Buffer.alloc(0);
    this.closed = false; this.t0 = Date.now(); this.moveSeq = 0; this.offset = 0; this.shotSeq = 0; this.alive = true; }
  connect() {
    return new Promise((res, rej) => {
      this.s = net.connect(this.port, this.host, res); this.s.on('error', rej);
      // Nagle 끔: 켜져 있으면 Windows 지연 ACK(약 200ms) 동안 핑이 묶여 시계 추정이 미래로 어긋난다 (CS_FIRE 미래 시각 거부)
      this.s.setNoDelay(true);
      this.s.on('data', d => {
        this.buf = Buffer.concat([this.buf, d]);
        while (this.buf.length >= 5) {
          const len = this.buf.readUInt16LE(1); if (this.buf.length < 5 + len) break;
          const m = parse(this.buf.subarray(5, 5 + len)); this.buf = this.buf.subarray(5 + len);
          m.at = Date.now(); this.msgs.push(m); this.all.push(m);
          if (m.type === T.SC_CORRECT) { this.x = m.x; this.z = m.z; }
          if (m.type === T.SC_RESPAWN) { this.x = m.x; this.z = m.z; this.alive = true; }
          if (m.type === T.SC_DEATH_INFO) this.alive = false;
        }
      });
      this.s.on('close', () => { this.closed = true; });
    });
  }
  send(w) { if (!this.closed) this.s.write(w.packet()); }
  async wait(type, pred = () => true, ms = 2000) {
    const end = Date.now() + ms;
    while (Date.now() < end) {
      const i = this.msgs.findIndex(m => m.type === type && pred(m));
      if (i >= 0) return this.msgs.splice(i, 1)[0];
      await sleep(10);
    }
    return null;
  }
  drop(type) { this.msgs = this.msgs.filter(m => m.type !== type); }
  last(type, pred = () => true) { for (let i = this.all.length - 1; i >= 0; i--) if (this.all[i].type === type && pred(this.all[i])) return this.all[i]; return null; }
  // v8 입장: team 0 L / 1 R, mode 0 혼자 / 1 생성 / 2 참가, code 6자, token 16자
  enterPacket(name, team = 0, mode = 0, code = '', token = '', version = 17, gameMode = 0, squad = 0) {
    return new W(T.CS_ENTER_GAME).u32(version).name(name).u8(team).u8(mode).ascii(code, 6).ascii(token, 16).u8(gameMode).u8(squad);   // v14 + Mode, Squad
  }
  async enter(name, team = 0, mode = 0, code = '', token = '', gameMode = 0) {
    this.send(this.enterPacket(name, team, mode, code, token, 17, gameMode));
    this.me = await this.wait(T.SC_ENTER_GAME);
    if (!this.me || this.me.result !== 0) return this.me;
    this.x = this.me.x; this.z = this.me.z; this.id = this.me.id; this.team = this.me.team;
    await this.syncClock();
    return this.me;
  }
  now() { return Date.now() - this.t0; }
  // 서버 시각 추정: 핑 4번 중 왕복이 가장 짧은 것 (서버 Content 틱 대기·네트워크 지연이 가장 적은 표본)
  async syncClock(n = 4) {
    let best = null;
    for (let i = 0; i < n; i++) {
      const sent = this.now(); this.send(new W(T.CS_PING).u32(sent));
      const pg = await this.wait(T.SC_PONG, m => m.client === (sent >>> 0), 1000);
      if (!pg) continue;
      const rtt = this.now() - sent;
      if (!best || rtt < best.rtt) best = { rtt, offset: pg.server + rtt / 2 - this.now() };
      await sleep(20);
    }
    if (best) { this.offset = best.offset; this.rtt = best.rtt; }
  }
  serverNow() { return Math.floor(this.now() + this.offset); }
  move(x, z, vx, vz) { this.x = x; this.z = z; this.send(new W(T.CS_MOVE).f(x).f(z).f(vx).f(vz).f(0).u16(++this.moveSeq).u32(0)); }
  async walkTo(tx, tz, stopDist = 0.3) {
    for (let i = 0; i < 2000; i++) {
      const dx = tx - this.x, dz = tz - this.z, d = Math.hypot(dx, dz);
      if (d <= stopDist) break;
      const step = Math.min(1.3, d);
      this.move(this.x + dx / d * step, this.z + dz / d * step, dx / d * 13, dz / d * 13);
      await sleep(100);
    }
    this.move(this.x, this.z, 0, 0);
    await sleep(60);
  }
  capture(regionNo, begin = 1) { this.send(new W(T.CS_CAPTURE).u8(begin).u8(regionNo)); }
  // v9 로비 (입장 전)
  lobbyCreate(name, version = 17) { this.send(new W(T.CS_LOBBY_CREATE).u32(version).name(name)); }
  lobbyJoin(name, code, version = 17) { this.send(new W(T.CS_LOBBY_JOIN).u32(version).name(name).ascii(code, 6)); }
  // 입장 시퀀스 뒤 위치·id 채우기 (로비 시작으로 들어간 경우)
  async adopt(me) {
    this.me = me; this.x = me.x; this.z = me.z; this.id = me.id; this.team = me.team;
    await this.syncClock();
  }
  fire(tx, tz) {
    const dx = tx - this.x, dz = tz - this.z, d = Math.hypot(dx, dz) || 1;
    const seq = ++this.shotSeq;
    this.send(new W(T.CS_FIRE).u32(seq).u8(1).f(this.x).f(this.z).f(dx / d).f(dz / d).u32(this.serverNow() - 60).u8(0).u8(0));
    return { seq, dist: d, dx: dx / d, dz: dz / d };
  }
  hit(shot, target) {
    this.send(new W(T.CS_HIT_REPORT).u8(1).u32(shot.seq).u8(0).u32(target.id).f(target.x - shot.dx * 0.4).f(target.z - shot.dz * 0.4));
  }
  // 권총으로 target을 죽인다 (20 x 5). target은 정지해 있어야 한다
  async kill(target) {
    await sleep(300);
    for (let i = 0; i < 5; i++) {
      const s = this.fire(target.x, target.z);
      await sleep(Math.min(1500, s.dist / 100 * 1000) + 20);
      this.hit(s, target);
      await sleep(300);
    }
    return target.wait(T.SC_DEATH_INFO, () => true, 2000);
  }
  close() { if (this.s) this.s.destroy(); }
}

// 테스트 BMP (8bit 팔레트: 0 흰색, 1 파랑(깃발), 2 초록(부활 거점)). points: [{x, z, c}]. v0.20 맵 840 x 600
function writeBmp(path, points, width = 840, height = 600) {
  const fs = require('fs');
  const stride = Math.ceil(width / 4) * 4, pal = 256 * 4, off = 54 + pal, total = off + stride * height;
  const b = Buffer.alloc(total);
  b.write('BM', 0); b.writeUInt32LE(total, 2); b.writeUInt32LE(off, 10); b.writeUInt32LE(40, 14);
  b.writeInt32LE(width, 18); b.writeInt32LE(height, 22); b.writeUInt16LE(1, 26); b.writeUInt16LE(8, 28);
  b.writeUInt32LE(stride * height, 34); b.writeUInt32LE(256, 46);
  const setPal = (i, r, g, bl) => { b[54 + i * 4] = bl; b[54 + i * 4 + 1] = g; b[54 + i * 4 + 2] = r; };
  setPal(0, 255, 255, 255); setPal(1, 0, 0, 255); setPal(2, 0, 200, 0);
  for (const p of points) {
    const x = Math.floor(p.x), z = Math.floor(p.z);   // 저장 행 = 아래부터 → 행 z
    b[off + z * stride + x] = p.c;
  }
  fs.writeFileSync(path, b);
}

module.exports = { REGIONS, T, W, Bot, parse, parseInv16, parseContents16, check, sleep, region, writeBmp, failures: () => failures };
