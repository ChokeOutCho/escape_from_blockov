#pragma once
////////////////////////////////////////////////////////////////////////
// game_config.txt 로드 (game-spec 10.6). "key": value 형식(JSON 유사), 키 수 제한 없음.
// 없는 키는 기본값 유지.
////////////////////////////////////////////////////////////////////////
#include <string>
#include <fstream>
#include <sstream>
#include <cstdlib>
#include <cctype>
#include <vector>

struct GameConfig
{
	// 네트워크 (echo_config.txt와 동일 의미)
	int port = 10301;
	int workerThreads = 8;
	int concurrentThreads = 8;
	int maxSessions = 1000;
	int sendBuf = 1000;
	bool zeroCopy = true;

	// 게임
	int roomCount = 4;
	int roomCapacity = 50;
	int battleTickMs = 33;
	int entryTickMs = 50;
	int viewSectorRadius = 1;
	int enterTimeoutMs = 10000;
	int heartbeatTimeoutMs = 180000;
	float moveSpeed = 12.0f;
	float characterRadius = 0.5f;
	int maxHp = 100;
	int maxRewindMs = 500;
	float hitTolerance = 1.0f;
	int defaultWeaponId = 1;

	std::string weaponsFile = "weapons.txt";
	// v16 인벤토리·장비 (game-spec 29장)
	std::string itemsFile = "items.txt";
	int inventoryBaseSlots = 6;        // 가방 없이 인벤토리 칸 수 (+ 가방 v1)
	int smokeMs = 20000;               // 연막 지속
	std::string startItems;            // 진영전 입장·부활 때 더 주는 아이템 "id:개수,..." (붕대·수류탄은 start_bandages·respawn_grenades)
	std::string brStartItems;          // 생존전 시작 아이템 "id:개수,..."
	int brBagLifetimeMs = 0;           // 생존전 사망 가방 수명 (0 = 판 끝까지)
	std::string obstacleMapFile = "../../map/obstacles.bmp";
	std::string floorMapFile;          // v13 바닥 높이 (비우면 obstacle_map과 같은 폴더의 floor.raw)
	// v13 높이·점프 (game-spec 24장). 클라 GameSession 상수와 같게 유지
	float jumpVelocity = 7.0f;         // v17: 최고 높이 v²/2g = 1.5m 그대로, 체공 2v/g = 0.86초 (v13 9.5 / 30)
	float gravity = 16.33f;
	float stepHeight = 0.4f;
	int jumpCooldownMs = 600;
	float heightTolerance = 0.3f;
	// v13 곡사·폭발 (game-spec 25장)
	int maxGrenades = 3;
	int respawnGrenades = 1;           // 부활(입장)할 때 수류탄 수. 본진 진열대에서 이만큼 채운다
	float knockbackMax = 6.0f;         // 폭발 중심에서 밀려나는 최대 거리 (반경 끝에서 0)
	int knockbackMs = 300;
	float blastMinMult = 0.3f;         // 반경 끝 피해 배율
	float selfBlastMult = 0.5f;        // 내 폭발에 내가 맞을 때
	float lobMinDist = 4.0f;           // 곡사 최소 거리 (클라 진동 범위)
	int throwCooldownMs = 800;
	float sprintMultiplier = 1.2f;     // Shift 달리기 속도 배율 (클라에 SC_ENTER_GAME으로 전달)

	// v6 아이템·구르기·에어드랍·가방 (game-spec 6)
	int airdropIntervalMs = 60000;    // 회차 주기 (빈 방에 첫 입장 시 즉시 1회차 후 이 주기로)
	int airdropNoticeMs = 30000;      // 투하 예고: 이 시간 전에 위치를 정해 방 전체에 공개 (주기보다 길면 주기만큼)
	int coverRegenMs = 30000;         // 파괴된 엄폐물 재생 시간
	int airdropMax = 7;               // 방당 최대 (인원 기준 상한의 상한)
	int airdropPlayersPer = 30;       // 방 인원 N명당 1개 (올림, 최소 1)
	int bagLifetimeMs = 15000;
	int startBandages = 2;
	int maxBandages = 5;
	int bandageHeal = 30;
	int bandageMs = 2000;
	int rollMs = 250;
	float rollSpeedMult = 3.0f;
	// v9 스태미나 (19.17-3)
	float staminaMax = 100.0f;
	float staminaSprintPerSec = 20.0f;
	float staminaRoll = 30.0f;
	int staminaRegenDelayMs = 800;
	float staminaRegenPerSec = 25.0f;
	float staminaResume = 20.0f;
	// v9 빈사 (19.15, 19.17-4)
	float downedHp = 100.0f;
	float downedDecayPerSec = 6.0f;   // 빈사 지속 = downed_hp / 이 값 (respawn_ms보다 길면 자동으로 늘림)
	float downedSpeed = 2.0f;
	int reviveMs = 5000;
	float reviveRange = 2.0f;
	int reviveHp = 30;
	float interactRange = 2.5f;
	int bagOpenMs = 1000;
	int airdropOpenMs = 2000;

	// v8 진영전 (game-spec 18장)
	int teamCapacity = 100;           // 더미가 맞추는 진영 목표 인원
	int teamHumanMax = 100;           // 진영당 사람 최대
	int teamHardMax = 120;            // 진영당 최대 (사람 + 더미)
	std::string dummyToken;           // 더미 식별 토큰 (비면 더미 기능 끔, 16자 이하)
	float captureRange = 6.0f;
	int captureBaseMs = 10000;        // 1명 점령 시간
	float captureExtraMult = 0.5f;    // 1명 늘 때마다 속도 +50%
	int captureMaxHolders = 4;        // 인원 차 상한
	float captureDecayPerSec = 1.0f;  // 아무도 잡지 않을 때 게이지 감소 (%/초)
	int isolateFlipMs = 30000;
	int respawnMs = 30000;
	int spawnBlockMs = 30000;
	float spawnRadius = 8.0f;
	int warResultMs = 15000;
	int scoreKill = 10;
	int scoreCapturePer10 = 1;
	int scoreCaptureDone = 20;
	float airdropFlagOffsetMin = 10.0f;
	float airdropFlagOffsetMax = 25.0f;
	int partyMax = 4;
	int partyCodeTtlMs = 60000;
	int partyInviteMs = 10000;
	int partyPosIntervalMs = 1000;
	int captureStateIntervalMs = 250;
	// v10 (game-spec 20장)
	float rollDistance = 0.0f;        // 구르기 거리 (이동속도와 무관). 0 = 이전 규칙(이동속도 × roll_speed_mult)
	bool captureViaNeutral = false;   // 점령: 상대 소유 → 중립 → 내 소유 (고립도 중립으로). false = 이전 규칙
	int militiaMs = 10000;            // 민병대: 본진 열에 들어가면 +militia_bonus에서 0으로 줄어듦
	float militiaBonus = 2.0f;        // +200%
	int zoneHealPerSec = 2;           // 우리 깃발 점령 원·본진 열 안에서 초당 회복
	float rackRange = 12.0f;          // 본진 진열대(본진 부활 거점)에서 무기를 가져갈 수 있는 거리
	float partySpawnRadius = 3.0f;    // 파티원은 같은 거점에 이 반경으로 모여서 스폰

	// v14 생존전 (game-spec 26장). 방 번호 room_count..room_count+br_room_count-1이 생존전 방
	struct ZoneStage { int waitMs, shrinkMs; float radius, dps; };
	int brRoomCount = 0;
	int brCapacity = 100;             // 한 판 인원 (사람 + 더미, 설계 결정 13: 100명)
	int brLobbyMs = 60000;            // 사람이 br_min_humans명 이상이면 이 시간 뒤 시작
	int brFullStartMs = 5000;         // 정원이 차면 이 시간 안에 시작
	int brMinHumans = 1;              // 대기실 카운트다운 시작 조건 (0 = 빈 방에서도 카운트다운·더미 채우기, 스트레스 테스트용)
	int brEndMs = 15000;              // 결과 표시 → 대기실로
	float brPlaneSpeed = 30.0f;
	int brFallMs = 10000;
	float brFallSpeed = 18.0f;        // 낙하 중 수평 최대 속도
	float brAutoDropFrac = 0.9f;      // 사람은 경로의 이 비율에서 자동으로 뛰어내림 (더미는 0.15~0.85 무작위)
	int brWeaponId = -1;              // 생존전 시작 무기 (-1 = default_weapon_id. 4단계에서 맨손)
	int brGrenades = 0;               // 생존전 시작 수류탄
	// v17 (33장)
	std::string lootFile = "loot.txt";                  // 바닥 아이템 확률 표
	std::string lootPointsFile;                         // 파밍 지점 (비우면 obstacle_map과 같은 폴더의 loot_points.txt)
	bool brLoot = true;                                 // 생존전 바닥 아이템
	bool brDummyGuns = true;                            // 생존전 더미는 무작위 주무기 하나로 시작 (줍지 못하므로)
	float coverDamageMult = 1.0f;                       // 파괴 가능 엄폐물이 받는 피해 배율 (체력 300 기준 피해 -> 엄폐물 체력 10~100)
	float burnDamage = 1.0f;                            // 화상 1당 초당 피해
	int shrimpRegenMs = 20000;                          // 새우: 회복이 끝날 때까지
	float brLobbyX = 690.0f, brLobbyZ = 268.0f, brLobbyRadius = 12.0f;   // 대기실 (테스트 모드면 테스트 섹터)
	bool brFill = true;               // 카운트다운 동안 빈자리를 더미 허브에 요청
	float brZoneMinLand = 0.3f;       // 다음 원 안 땅 비율 하한
	// 단계: 대기(공지 후) ms, 줄어드는 ms, 다음 원 반지름, 원 밖 초당 피해. "60000,60000,300,1; ..."
	std::vector<ZoneStage> brZone = {
		{ 60000, 60000, 300, 1 }, { 60000, 45000, 180, 2 }, { 45000, 40000, 100, 4 },
		{ 40000, 30000, 55, 7 }, { 30000, 25000, 25, 10 }, { 20000, 20000, 0, 15 } };
	int brZoneFirstMs = 0;            // 첫 공지 = 비행 끝 + 낙하 시간 + 이 값

	// 테스트 모드: 모든 플레이어를 한 섹터(test_spawn_sector_x/y, 기본 0,0)에 스폰
	bool testMode = false;
	int testSpawnSectorX = 0;
	int testSpawnSectorY = 0;
	float testSpawnX = -1.0f, testSpawnZ = -1.0f;     // v16: 테스트 스폰 중심 월드 좌표 (0 이상이면 섹터 대신, 섹터 크기가 바뀌어도 테스트 위치 유지)
	int testSpawnRadius = -1;         // 테스트 모드 스폰 범위: -1 = 섹터 전체, 0 = 섹터 중심, >0 = 중심에서 반경 (m)
	std::string testTerritory;        // 테스트 모드 시작 영토: 13글자 'L'/'R'/'N' (거점 순서 WarMapData::Points, 본진은 무시)

	bool Load(const char* path)
	{
		std::ifstream f(path);
		if (!f) return false;
		std::stringstream ss;
		ss << f.rdbuf();
		std::string s = ss.str();

		size_t i = 0;
		while ((i = s.find('"', i)) != std::string::npos)
		{
			size_t e = s.find('"', i + 1);
			if (e == std::string::npos) break;
			std::string key = s.substr(i + 1, e - i - 1);
			size_t c = s.find(':', e);
			if (c == std::string::npos) break;
			size_t v = c + 1;
			while (v < s.size() && isspace((unsigned char)s[v])) v++;
			std::string val;
			if (v < s.size() && s[v] == '"')
			{
				size_t ve = s.find('"', v + 1);
				if (ve == std::string::npos) break;
				val = s.substr(v + 1, ve - v - 1);
				i = ve + 1;
			}
			else
			{
				size_t ve = v;
				while (ve < s.size() && s[ve] != ',' && s[ve] != '}' && s[ve] != '\n' && s[ve] != '\r') ve++;
				val = s.substr(v, ve - v);
				while (!val.empty() && isspace((unsigned char)val.back())) val.pop_back();
				i = ve;
			}
			Apply(key, val);
		}
		return true;
	}

private:
	static bool ToBool(const std::string& v) { return v == "true" || v == "1"; }
	static std::vector<ZoneStage> ParseZone(const std::string& v)
	{
		std::vector<ZoneStage> out;
		std::stringstream ss(v);
		std::string item;
		while (std::getline(ss, item, ';'))
		{
			// "대기ms,줄어드는ms,반지름,초당피해" (sscanf는 SDL 검사에서 막히므로 strtol/strtof)
			const char* s = item.c_str();
			char* e = nullptr;
			ZoneStage z{};
			float v[4];
			int got = 0;
			for (; got < 4; got++)
			{
				while (*s == ' ' || *s == '\t' || *s == ',') s++;
				v[got] = strtof(s, &e);
				if (e == s) break;
				s = e;
			}
			if (got == 4) { z.waitMs = (int)v[0]; z.shrinkMs = (int)v[1]; z.radius = v[2]; z.dps = v[3]; out.push_back(z); }
		}
		return out;
	}

	void Apply(const std::string& k, const std::string& v)
	{
		int n = atoi(v.c_str());
		float fl = (float)atof(v.c_str());
		if (k == "port") port = n;
		else if (k == "workerTH_Pool_size") workerThreads = n;
		else if (k == "concurrentTH_size") concurrentThreads = n;
		else if (k == "maxofsession") maxSessions = n;
		else if (k == "sendbuf") sendBuf = n;
		else if (k == "zerocopy") zeroCopy = ToBool(v);
		else if (k == "room_count") roomCount = n;
		else if (k == "room_capacity") roomCapacity = n;
		else if (k == "battle_tick_ms") battleTickMs = n;
		else if (k == "entry_tick_ms") entryTickMs = n;
		else if (k == "view_sector_radius") viewSectorRadius = n;
		else if (k == "enter_timeout_ms") enterTimeoutMs = n;
		else if (k == "heartbeat_timeout_ms") heartbeatTimeoutMs = n;
		else if (k == "move_speed") moveSpeed = fl;
		else if (k == "character_radius") characterRadius = fl;
		else if (k == "max_hp") maxHp = n;
		else if (k == "max_rewind_ms") maxRewindMs = n;
		else if (k == "hit_tolerance") hitTolerance = fl;
		else if (k == "default_weapon_id") defaultWeaponId = n;
		else if (k == "weapons_file") weaponsFile = v;
		else if (k == "items_file") itemsFile = v;
		else if (k == "inventory_base_slots") inventoryBaseSlots = n;
		else if (k == "smoke_ms") smokeMs = n;
		else if (k == "start_items") startItems = v;
		else if (k == "br_start_items") brStartItems = v;
		else if (k == "br_bag_lifetime_ms") brBagLifetimeMs = n;
		else if (k == "obstacle_map") obstacleMapFile = v;
		else if (k == "floor_map") floorMapFile = v;
		else if (k == "jump_velocity") jumpVelocity = fl;
		else if (k == "gravity") gravity = fl;
		else if (k == "step_height") stepHeight = fl;
		else if (k == "jump_cooldown_ms") jumpCooldownMs = n;
		else if (k == "height_tolerance") heightTolerance = fl;
		else if (k == "max_grenades") maxGrenades = n;
		else if (k == "respawn_grenades") respawnGrenades = n;
		else if (k == "knockback_max") knockbackMax = fl;
		else if (k == "knockback_ms") knockbackMs = n;
		else if (k == "blast_min_mult") blastMinMult = fl;
		else if (k == "self_blast_mult") selfBlastMult = fl;
		else if (k == "lob_min_dist") lobMinDist = fl;
		else if (k == "throw_cooldown_ms") throwCooldownMs = n;
		else if (k == "sprint_multiplier") sprintMultiplier = fl;
		else if (k == "airdrop_interval_ms") airdropIntervalMs = n;
		else if (k == "airdrop_notice_ms") airdropNoticeMs = n;
		else if (k == "cover_regen_ms") coverRegenMs = n;
		else if (k == "airdrop_max") airdropMax = n;
		else if (k == "airdrop_players_per") airdropPlayersPer = n;
		else if (k == "bag_lifetime_ms") bagLifetimeMs = n;
		else if (k == "start_bandages") startBandages = n;
		else if (k == "max_bandages") maxBandages = n;
		else if (k == "bandage_heal") bandageHeal = n;
		else if (k == "bandage_ms") bandageMs = n;
		else if (k == "roll_ms") rollMs = n;
		else if (k == "roll_speed_mult") rollSpeedMult = fl;
		else if (k == "stamina_max") staminaMax = fl;
		else if (k == "stamina_sprint_per_sec") staminaSprintPerSec = fl;
		else if (k == "stamina_roll") staminaRoll = fl;
		else if (k == "stamina_regen_delay_ms") staminaRegenDelayMs = n;
		else if (k == "stamina_regen_per_sec") staminaRegenPerSec = fl;
		else if (k == "stamina_resume") staminaResume = fl;
		else if (k == "downed_hp") downedHp = fl;
		else if (k == "downed_decay_per_sec") downedDecayPerSec = fl;
		else if (k == "downed_speed") downedSpeed = fl;
		else if (k == "revive_ms") reviveMs = n;
		else if (k == "revive_range") reviveRange = fl;
		else if (k == "revive_hp") reviveHp = n;
		else if (k == "interact_range") interactRange = fl;
		else if (k == "bag_open_ms") bagOpenMs = n;
		else if (k == "airdrop_open_ms") airdropOpenMs = n;
		else if (k == "team_capacity") teamCapacity = n;
		else if (k == "team_human_max") teamHumanMax = n;
		else if (k == "team_hard_max") teamHardMax = n;
		else if (k == "dummy_token") dummyToken = v.substr(0, 16);
		else if (k == "capture_range") captureRange = fl;
		else if (k == "capture_base_ms") captureBaseMs = n;
		else if (k == "capture_extra_mult") captureExtraMult = fl;
		else if (k == "capture_max_holders") captureMaxHolders = n;
		else if (k == "capture_decay_per_sec") captureDecayPerSec = fl;
		else if (k == "isolate_flip_ms") isolateFlipMs = n;
		else if (k == "respawn_ms") respawnMs = n;
		else if (k == "spawn_block_ms") spawnBlockMs = n;
		else if (k == "spawn_radius") spawnRadius = fl;
		else if (k == "war_result_ms") warResultMs = n;
		else if (k == "score_kill") scoreKill = n;
		else if (k == "score_capture_per10") scoreCapturePer10 = n;
		else if (k == "score_capture_done") scoreCaptureDone = n;
		else if (k == "airdrop_flag_offset_min") airdropFlagOffsetMin = fl;
		else if (k == "airdrop_flag_offset_max") airdropFlagOffsetMax = fl;
		else if (k == "party_max") partyMax = n;
		else if (k == "party_code_ttl_ms") partyCodeTtlMs = n;
		else if (k == "party_invite_ms") partyInviteMs = n;
		else if (k == "party_pos_interval_ms") partyPosIntervalMs = n;
		else if (k == "capture_state_interval_ms") captureStateIntervalMs = n;
		else if (k == "roll_distance") rollDistance = fl;
		else if (k == "capture_via_neutral") captureViaNeutral = ToBool(v);
		else if (k == "militia_ms") militiaMs = n;
		else if (k == "militia_bonus") militiaBonus = fl;
		else if (k == "zone_heal_per_sec") zoneHealPerSec = n;
		else if (k == "rack_range") rackRange = fl;
		else if (k == "party_spawn_radius") partySpawnRadius = fl;
		// MSVC는 else-if 사슬이 128단을 넘으면 C1061 → 사슬을 둘로 나눈다 (키가 겹치지 않으므로 같은 동작)
		if (k == "loot_file") lootFile = v;
		else if (k == "loot_points_file") lootPointsFile = v;
		else if (k == "br_loot") brLoot = ToBool(v);
		else if (k == "br_dummy_guns") brDummyGuns = ToBool(v);
		else if (k == "cover_damage_mult") coverDamageMult = fl;
		else if (k == "burn_damage") burnDamage = fl;
		else if (k == "shrimp_regen_ms") shrimpRegenMs = n;
		else if (k == "br_room_count") brRoomCount = n;
		else if (k == "br_capacity") brCapacity = n;
		else if (k == "br_lobby_ms") brLobbyMs = n;
		else if (k == "br_full_start_ms") brFullStartMs = n;
		else if (k == "br_min_humans") brMinHumans = n;
		else if (k == "br_end_ms") brEndMs = n;
		else if (k == "br_plane_speed") brPlaneSpeed = fl;
		else if (k == "br_fall_ms") brFallMs = n;
		else if (k == "br_fall_speed") brFallSpeed = fl;
		else if (k == "br_auto_drop_frac") brAutoDropFrac = fl;
		else if (k == "br_weapon_id") brWeaponId = n;
		else if (k == "br_grenades") brGrenades = n;
		else if (k == "br_lobby_x") brLobbyX = fl;
		else if (k == "br_lobby_z") brLobbyZ = fl;
		else if (k == "br_lobby_radius") brLobbyRadius = fl;
		else if (k == "br_fill") brFill = ToBool(v);
		else if (k == "br_zone_min_land") brZoneMinLand = fl;
		else if (k == "br_zone_first_ms") brZoneFirstMs = n;
		else if (k == "br_zone") { auto z = ParseZone(v); if (!z.empty()) brZone = z; }
		else if (k == "test_mode") testMode = ToBool(v);
		else if (k == "test_spawn_sector_x") testSpawnSectorX = n;
		else if (k == "test_spawn_sector_y") testSpawnSectorY = n;
		else if (k == "test_spawn_x") testSpawnX = fl;
		else if (k == "test_spawn_z") testSpawnZ = fl;
		else if (k == "test_spawn_radius") testSpawnRadius = n;
		else if (k == "test_territory") testTerritory = v;
	}
};
