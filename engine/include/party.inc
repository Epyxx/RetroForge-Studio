; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Game state of the party (engine/logic/party.s), in bank $7E.

.ifndef RF_PARTY_INC
RF_PARTY_INC = 1

.global game_gold: far, game_party: far, game_party_size: far, game_items: far, game_actors: far, game_flags: far
.global game_time: far, game_steps: far
.global pt_amount, pt_steps
.global pt_learned: far, pt_learned_n: far

FLAG_NO_MENU    = 1                     ; game_flags: X does not open the main menu
FLAG_NO_SAVE    = 2                     ; game_flags: the main menu cannot save
FLAG_NO_HUD     = 4                     ; game_flags: the HUD is hidden (Show/hide HUD)
MAX_ACTORS      = 32
MAX_PARTY       = 4

; game_actors: ACTOR_SIZE bytes per actor (index = id - 1)
ACTOR_SIZE      = 64
ACT_LEVEL       = 0                     ; word
ACT_EXP         = 2                     ; 3 bytes + 0
ACT_HP          = 6                     ; word
ACT_MP          = 8                     ; word
ACT_EQUIP       = 10                    ; 5 bytes: weapon, shield, helmet, armor, accessory
ACT_NAME        = 16                    ; up to 16 characters, $00-terminated
NAME_LENGTH     = 16
ACT_NAME_STRIP  = 34                    ; word: menu strip of the name
ACT_STATES      = 36                    ; dword: states (bit n - 1 = state n)
ACT_SKILLS      = 40                    ; skill ids in the order learned, $00 after the last
MAX_SKILLS      = 24                    ; skills an actor can know

; battle requests (fight.s req_fight, req_flags; the map loop runs them)
.global req_fight: far, req_flags: far, fight_result: far
FREQ_ESCAPE     = 1                     ; req_flags: the party may escape
FREQ_BRANCHES   = 2                     ;   a defeat does not end the game (the event goes on)
FREQ_ON         = 4                     ;   a battle is requested (0: none)
FIGHT_VICTORY   = 1                     ; fight_result
FIGHT_DEFEAT    = 2
FIGHT_ESCAPED   = 3                     ; (also the end of the battle by an event)

.endif
