"""Teams, sides, winners and score from made-up matches; no decoder, app or real match data."""
import contextlib
import hashlib
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

import build_stream_match as builder
import validate_stream_match as validator


ROOT = Path(__file__).resolve().parents[2]
ROUND_MS = 20000
GUN, ABILITY = 4000, 4001


class MadeUpMatch:
    """A match of 20 s rounds: buy phase at 0 s, combat at 5 s, round end at 15 s. Red players come first in the list."""

    def __init__(self, base, red=5, blue=5, attackers=('red', 'red', 'blue', 'blue'), distance=10000):
        self.base, self.red, self.count, self.attackers, self.distance = Path(base), red, red + blue, list(attackers), distance
        self.rows, self.envelope, self.moves, self.dropped, self.truncated, self.absent = [], [], {}, [], False, {}
        self.start = [1 + i * ROUND_MS for i in range(len(self.attackers))]

    def side(self, player): return 'red' if player < self.red else 'blue'

    def at(self, round_number, second): return self.start[round_number - 1] + int(second * 1000)

    def group(self, t, actor, path, payload):
        self.rows.append(dict(type='export_group_received', time_ms=t, actor_net_guid=actor, object_net_guid=actor, export_group_path=path, payload=payload))

    def rpc(self, t, name, payload, actor=90):
        self.rows.append(dict(type='rpc_received', time_ms=t, packet_id=t, actor_net_guid=actor, class_path='/Game/Made/Bomb', function_name=name, payload=payload))

    def kill(self, round_number, second, killer, victim, weapon=GUN):
        t = self.at(round_number, second)
        self.envelope.append(dict(time_ms=t, group='characterDeath', observed_uint32_words=[1000 + killer, 1000 + victim], source_chunk_offset=t))
        self.rpc(t, 'MulticastNotifyDamage_Point', dict(DamageKilledTarget=True, KillCreditPlayerState=ref(2000 + killer), DamagerPlayerState=ref(2000 + killer),
                 RegionalDamage='regional_damage__headshot', DamagedBone='Head', EquippableUsed=ref(weapon)), 1000 + victim)

    def fall(self, round_number, second, victim):
        """A death nobody is credited with: the spike or a long drop."""
        t = self.at(round_number, second)
        self.envelope.append(dict(time_ms=t, group='characterDeath', observed_uint32_words=[90, 1000 + victim], source_chunk_offset=t))

    def eliminate(self, round_number, side, second=6, spare=0):
        losers = [p for p in range(self.count) if self.side(p) == side and not self.gone(p, round_number)]
        killer = next(p for p in range(self.count) if self.side(p) != side)
        for i, player in enumerate(losers[:len(losers) - spare]): self.kill(round_number, second + i / 10, killer, player)

    def pickup(self, round_number, player, second=1): self.rpc(self.at(round_number, second), 'BombPickedUpRPC', dict(NewBombHolder=ref(1000 + player)))

    def plant(self, round_number, player, second=7, site=None):
        t = self.at(round_number, second)
        self.rpc(t - 400, 'BombPlantStartRPC', dict(Planter=ref(1000 + player)))
        self.rpc(t, 'BombPlantedRPC', dict(BombPlanter=ref(1000 + player), PlantLocation=dict(x=1, y=2, z=3), **({} if site is None else dict(PlantSite=site))))
        self.envelope.append(dict(time_ms=t, group='spikePlanted', observed_uint32_words=[]))

    def defuse(self, round_number, player, second=12):
        t = self.at(round_number, second)
        self.rpc(t - 400, 'BombDefuseStartRPC', dict(Defuser=ref(1000 + player)))
        self.rpc(t, 'BombDefusedRPC', dict(DefusingCharacter=ref(1000 + player)))
        self.envelope.append(dict(time_ms=t, group='spikeDefused', observed_uint32_words=[]))

    def explode(self, round_number, second=13): self.envelope.append(dict(time_ms=self.at(round_number, second), group='spikeExploded', observed_uint32_words=[]))

    def gone(self, player, round_number): return round_number in self.absent.get(player, ())

    def results(self, winners, reason='elimination', names=('Red', 'Blue')):
        """The game state's own result rows. winners = 'red'/'blue' per round."""
        for number, winner in enumerate(winners):
            attack = self.attackers[number]
            team = lambda side: dict(TeamName=names[side == 'blue'], TeamNumber=1, TeamOutcome=1 if side == winner else 2, TeamRole='attacker' if side == attack else 'defender')
            self.group(self.at(number + 1, 15), 26, '/Game/GameModes/Made/MadeGameState.MadeGameState_C', dict(RoundResults=dict(DeclaredCount=number + 1, Updates=[
                dict(RoundNumber=number, WinningTeam=names[winner == 'blue'], WinningTeamRole='attacker' if winner == attack else 'defender', RoundResult=reason, TeamResults=[team('red'), team('blue')])])))

    def reports(self, name=lambda player, side: side.capitalize(), players=None):
        for player in range(self.count) if players is None else players:
            self.group(2, 2000 + player, '/Game/GameModes/Made/MadePlayerState.MadePlayerState_C', dict(Subject='made-up-subject-%d' % player))
            self.group(3, 200, '/Game/GameModes/Made/Made_CombatReportComponent.Made_CombatReportComponent_C', dict(Rounds=dict(Updates=[dict(Reports=dict(Updates=[
                dict(Interactions=dict(Updates=[dict(Subject='made-up-subject-%d' % player, Team=name(player, self.side(player)))]))]))])))

    def states(self, side=None, wins=None, roles=True, t=2):
        for player in range(self.count):
            self.group(t, 2000 + player, '/Game/GameModes/Made/MadePlayerState.MadePlayerState_C', dict(AssignedTeamState=ref(50 if (side or self.side)(player) == 'red' else 48)))
        for actor, team in ((50, 'red'), (48, 'blue')):
            self.group(t, actor, '/Script/ShooterGame.BaseTeamState', dict(TeamComponent=ref(62 if team == 'red' else 64, team.capitalize() + 'Team'), Wins=0))
            for number, attack in enumerate(self.attackers if roles else ()):
                self.group(self.start[number] if number else t, actor, '/Script/ShooterGame.BaseTeamState', dict(TeamRole='attacker' if attack == team else 'defender'))
            for number, value in enumerate(wins[team] if wins else ()):
                self.group(self.at(number + 1, 15), actor, '/Script/ShooterGame.BaseTeamState', dict(Wins=value))

    def place(self, player, round_number):
        attack = self.attackers[round_number - 1] == self.side(player)
        return self.moves.get((player, round_number), (0 if attack else self.distance, player * 100, 100))

    def build(self, schema=9):
        export = self.base / 'export'; export.mkdir(); vrf = self.base / 'source.vrf'; vrf.write_bytes(b'made-up source')
        events, movement = [], []
        for player in range(self.count):
            guid, state = 1000 + player, 2000 + player
            path = '/Game/Characters/Agent{0}/Agent{0}_PC.Agent{0}_PC_C'.format(player)
            events += [dict(type='actor_spawned', time_ms=0, actor_net_guid=guid, replication_class_path=path, location=dict(x=0, y=0, z=100)),
                       dict(type='export_group_received', time_ms=0, actor_net_guid=guid, object_net_guid=guid, export_group_path=path, payload=dict(PlayerState=ref(state), Controller=ref(3000 + player))),
                       dict(type='export_group_received', time_ms=0, actor_net_guid=state, object_net_guid=state, export_group_path='/Game/GameModes/Made/MadePlayerState.MadePlayerState_C',
                            payload=dict(SpawnedCharacter=ref(guid), PossessedCharacter=ref(guid)))]
            for number, start in enumerate(self.start, 1):
                if self.gone(player, number): continue
                for tick, second in enumerate((.3, 5, 14)):
                    x, y, z = self.place(player, number) if second < 1 else (5000, player * 100, 100)
                    movement.append(dict(shooter_character_net_guid=guid, time_ms=start + int(second * 1000), position=dict(x=x, y=y, z=z), timestamp=number * 10 + tick, yaw=0, pitch=0, raw_yaw=0, raw_pitch=0))
        for guid, path in ((GUN, '/Game/Equippables/Guns/Made/MadeGun.MadeGun_C'), (ABILITY, '/Game/Characters/Agent0/S0/Ability_Q/Made.Made_C')):
            events.append(dict(type='actor_spawned', time_ms=0, actor_net_guid=guid, replication_class_path=path, location=dict(x=0, y=0, z=0)))
        envelope = [dict(time_ms=t, group='roundStarted', observed_uint32_words=[i]) for i, t in enumerate(self.start)] + self.envelope
        for i, t in enumerate(self.start):
            phases = ((0, 3), (5, 4)) if self.truncated and i == len(self.start) - 1 else ((0, 3), (5, 4), (15, 5))
            for second, phase in phases: self.rpc(t + second * 1000, 'ClientGamePhaseBegin', dict(NewPhase=phase), 99)
        events += sorted(self.rows, key=lambda r: r['time_ms'])
        if schema == 8: events = builder.payload_guids(events)
        for name, rows in (('events.ndjson', events), ('movement.ndjson', movement)): (export / name).write_text(''.join(json.dumps(r) + '\n' for r in rows))
        source = self.base / 'envelope.ndjson'; source.write_text(''.join(json.dumps(r) + '\n' for r in sorted(envelope, key=lambda r: r['time_ms'])))
        (export / 'manifest.json').write_text(json.dumps(dict(schema_version=schema, parse_status='completed', total_diagnostic_count=0, source_sha256=hashlib.sha256(vrf.read_bytes()).hexdigest(),
            duration_ms=self.start[-1] + ROUND_MS - 1, replay_build='made-up', parser_version='made-up', counts=dict(events=len(events), movement=len(movement)), dropped_optional_fields=self.dropped)))
        out = self.base / 'match'
        with patch.object(sys, 'argv', ['build_stream_match.py', '--export', str(export), '--vrf', str(vrf), '--envelope-events', str(source), '--out', str(out)]), contextlib.redirect_stdout(io.StringIO()):
            builder.main()
        self.validate()
        return json.loads((out / 'match-data.json').read_text())

    def validate(self):
        with patch.object(sys, 'argv', ['validate_stream_match.py', str(self.base / 'match'), '--root', str(self.base)]), contextlib.redirect_stdout(io.StringIO()):
            validator.main()

    def change(self, edit):
        """Rewrite the product with new pins, as a wrong builder would."""
        root = self.base / 'match'; path = root / 'match-data.json'; data = json.loads(path.read_text()); edit(data); path.write_text(json.dumps(data))
        manifest = json.loads((root / 'manifest.json').read_text()); manifest['outputs']['match-data.json'] = dict(sha256=validator.sha(path), bytes=path.stat().st_size)
        (root / 'manifest.json').write_text(json.dumps(manifest))


def ref(guid, path=None): return dict(net_guid=guid, path=path)


def teams(match): return ''.join(p['team'] for p in match['players'])


def sides(match): return ''.join(r['attackers'] or '?' for r in match['rounds'])


def winners(match): return ''.join(r['winner'] or '?' for r in match['rounds'])


class MatchTeamTests(unittest.TestCase):
    def match(self, **options):
        temp = tempfile.TemporaryDirectory(dir=ROOT / '.local' / 'tmp'); self.addCleanup(temp.cleanup)
        return MadeUpMatch(temp.name, **options)

    def played(self, **options):
        """Red picks the spike up in round 1 and loses rounds 1 and 3; blue loses rounds 2 and 4."""
        made = self.match(**options); made.pickup(1, 0)
        for number in range(1, len(made.start) + 1): made.eliminate(number, 'red' if number % 2 else 'blue')
        return made

    # --- who plays with whom ---
    def test_two_starting_places_give_teams_that_are_called_inferred(self):
        for red, blue in ((5, 5), (3, 2), (1, 1)):
            with self.subTest(red=red, blue=blue):
                match = self.played(red=red, blue=blue).build()
                self.assertEqual(teams(match), 'A' * red + 'B' * blue)
                self.assertTrue(all(p['team_inferred'] and p['team_source'].startswith('inferred') for p in match['players']))
                evidence = match['team_evidence']
                self.assertEqual((evidence['status'], evidence['names'], evidence['unresolved_players'], evidence['same_team_kills']), ('inferred', {}, [], 0))
                self.assertEqual([r['split'] for r in evidence['round_starts']], [[red, blue]] * 2 + [[red, blue]] * 2)

    def test_a_side_whose_last_player_dies_without_a_killer_has_lost(self):
        made = self.match(); made.pickup(1, 0)
        for number in range(1, 5): made.eliminate(number, 'red' if number % 2 else 'blue', spare=1)
        for number in range(1, 5): made.fall(number, 8, 4 if number % 2 else 9)
        match = made.build()
        self.assertEqual((winners(match), len(match['kills']), len(match['deaths_without_kill'])), ('BABA', 16, 4))
        self.assertEqual({r['win_reason'] for r in match['rounds']}, {'elimination'})

    def assert_unknown(self, match, reason):
        self.assertEqual(set(teams(match)), {'?'})
        self.assertEqual(match['team_evidence']['status'], 'unavailable'); self.assertRegex(match['team_evidence']['reason'], reason)
        self.assertEqual((sides(match), winners(match)), ('?' * len(match['rounds']),) * 2)
        self.assertTrue(all(r['score'] is None and r['winner_source'] == r['attackers_source'] == 'unknown' for r in match['rounds']))

    def test_players_who_all_start_together_have_unknown_teams(self):
        self.assert_unknown(self.played(distance=0).build(), 'two separate groups')

    def test_groups_that_start_close_together_have_unknown_teams(self):
        self.assert_unknown(self.played(distance=3000).build(), 'two separate groups')

    def test_a_player_who_starts_once_on_the_other_side_makes_the_teams_unknown(self):
        made = self.played(); made.moves[(0, 2)] = (10000, 50, 100)
        self.assert_unknown(made.build(), 'disagree about who belongs together')

    def test_a_gun_kill_inside_a_group_makes_the_teams_unknown_and_an_ability_kill_does_not(self):
        made = self.match(); made.kill(1, 6, 0, 1)
        self.assert_unknown(made.build(), 'weapon kill happened inside')
        made = self.match(); made.kill(1, 6, 0, 1, ABILITY); made.kill(1, 7, 2, 2)
        match = made.build()
        self.assertEqual((teams(match), match['team_evidence']['same_team_kills'], match['team_evidence']['cross_kills']), ('AAAAABBBBB', 1, 0))

    def test_one_round_start_needs_a_kill_that_confirms_it(self):
        self.assert_unknown(self.match(attackers=('red',)).build(), 'no kill confirms it')
        made = self.match(attackers=('red',)); made.kill(1, 6, 0, 9)
        self.assertEqual(teams(made.build()), 'AAAAABBBBB')

    def test_a_player_never_seen_at_a_round_start_is_the_only_unknown_one(self):
        match = self.late(self.played(), 9).build()
        self.assertEqual(teams(match), 'AAAAABBBB?')
        self.assertEqual(match['team_evidence']['unresolved_players'], [9])
        self.assertIn('no team evidence', match['players'][9]['team_source'])

    def late(self, made, player):
        """The player's first sample of every round comes after the round-start window."""
        build = made.build
        def write():
            text = json.dumps
            with patch.object(json, 'dumps', side_effect=lambda row, **k: text(dict(row, time_ms=row['time_ms'] + 3000) if isinstance(row, dict) and row.get('shooter_character_net_guid') == 1000 + player and row['time_ms'] % ROUND_MS == 301 else row, **k)):
                return build()
        made.build = write
        return made

    # --- recorded teams ---
    def test_the_recorded_team_state_comes_first_and_the_other_sources_agree(self):
        made = self.played(); made.states(wins=dict(red=[0, 1, 1, 2], blue=[1, 1, 2, 2])); made.reports()
        match = made.build()
        self.assertEqual(teams(match), 'AAAAABBBBB')
        self.assertFalse(any(p['team_inferred'] for p in match['players']))
        self.assertTrue(all(p['team_source'] == 'recorded: team state of the player' for p in match['players']))
        evidence = match['team_evidence']
        self.assertEqual((evidence['status'], evidence['names'], [s['result'] for s in evidence['sources']], evidence['conflicts']), ('recorded', dict(A='Red', B='Blue'), ['used', 'agrees', 'agrees'], []))
        self.assertEqual((evidence['recorded_wins'], match['rounds'][-1]['score']), (dict(A=2, B=2),) * 2)
        self.assertEqual((sides(match), {r['attackers_source'] for r in match['rounds']}), ('AABB', {'recorded'}))

    def test_combat_report_names_are_used_without_a_team_state_and_no_account_id_is_written(self):
        made = self.played(); made.reports()
        match = made.build()
        self.assertEqual((teams(match), match['team_evidence']['status'], match['team_evidence']['names']), ('AAAAABBBBB', 'recorded', dict(A='Red', B='Blue')))
        for path in (made.base / 'match').iterdir(): self.assertNotIn(b'made-up-subject', path.read_bytes(), path.name)

    def test_players_missing_in_the_reports_get_their_team_from_the_round_starts(self):
        made = self.played(); made.reports(players=range(9))
        match = made.build()
        self.assertEqual((teams(match), match['team_evidence']['status']), ('AAAAABBBBB', 'inferred'))
        self.assertEqual([p['team_inferred'] for p in match['players']], [False] * 9 + [True])

    def test_recorded_teams_work_without_separate_starting_places(self):
        made = self.played(distance=0); made.states()
        match = made.build()
        self.assertEqual((teams(match), match['team_evidence']['status'], sides(match), winners(match)), ('AAAAABBBBB', 'recorded', 'AABB', 'BABA'))

    def test_sources_that_disagree_give_unknown_teams(self):
        swapped = lambda player: 'red' if player in (0, 1, 2, 3, 9) else 'blue'
        for name, prepare in (('state and starts', lambda m: m.states(side=swapped)), ('reports and starts', lambda m: m.reports(name=lambda p, side: swapped(p).capitalize())),
                              ('state and reports', lambda m: (m.states(side=swapped), m.reports()))):
            with self.subTest(name):
                made = self.played(); prepare(made); self.assert_unknown(made.build(), 'disagree about the teams')

    def test_fields_the_decoder_could_not_read_count_as_not_recorded(self):
        swapped = lambda player: 'red' if player in (0, 1, 2, 3, 9) else 'blue'
        made = self.played(); made.states(side=swapped)
        made.dropped = [dict(export_group_path=path, field_name=name, message='made up', time_seconds=1) for path, name in
                        (('/Game/GameModes/Made/MadePlayerState.MadePlayerState_C', 'AssignedTeamState'), ('/Game/Made/Bomb', 'BombPickedUpRPC'))]
        match = made.build(); evidence = match['team_evidence']
        self.assertEqual((teams(match), evidence['status'], evidence['sources'][0]['result'], evidence['conflicts']), ('AAAAABBBBB', 'inferred', 'no answer', []))
        self.assertEqual((sum(e['kind'] == 'SpikePickup' for e in match['events']), match['spike_events_without_player']), (0, 1))
        manifest = json.loads((made.base / 'match/manifest.json').read_text())
        self.assertEqual(manifest['unread_optional_fields'], ['/Game/GameModes/Made/MadePlayerState.MadePlayerState_C AssignedTeamState', '/Game/Made/Bomb BombPickedUpRPC'])

    def test_a_player_with_two_recorded_teams_stays_unknown(self):
        made = self.played(); made.states(t=1); made.group(made.at(2, 10), 2009, '/Game/GameModes/Made/MadePlayerState.MadePlayerState_C', dict(AssignedTeamState=ref(50)))
        match = made.build()
        self.assertEqual((teams(match), match['team_evidence']['unresolved_players']), ('AAAAABBBB?', [9]))
        made = self.played(); made.reports(); made.reports(name=lambda p, side: 'Red', players=[9])
        self.assertEqual(teams(made.build()), 'AAAAABBBB?')

    def test_a_team_that_was_set_again_before_the_first_round_is_not_a_conflict(self):
        made = self.played(); made.states(t=2); made.rows.insert(0, dict(type='export_group_received', time_ms=1, actor_net_guid=2009, object_net_guid=2009,
            export_group_path='/Game/GameModes/Made/MadePlayerState.MadePlayerState_C', payload=dict(AssignedTeamState=ref(50))))
        made.start = [s + 100 for s in made.start]
        self.assertEqual(teams(made.build()), 'AAAAABBBBB')

    def test_three_recorded_teams_are_not_used(self):
        made = self.played(); made.reports(name=lambda p, side: ('Red', 'Blue', 'Green')[p % 3])
        match = made.build()
        self.assertEqual((teams(match), match['team_evidence']['status']), ('AAAAABBBBB', 'inferred'))
        self.assertIn('more than two teams', match['team_evidence']['sources'][1]['reason'])

    # --- sides ---
    def test_sides_follow_the_starting_place_whatever_the_half_length(self):
        for attackers in (('red',) * 4 + ('blue',) * 5, ('red',) * 12 + ('blue',) * 5, ('red', 'blue', 'red')):
            with self.subTest(attackers=attackers):
                match = self.played(attackers=attackers).build()
                self.assertEqual(sides(match), ''.join('A' if a == 'red' else 'B' for a in attackers))
                self.assertEqual({r['attackers_source'] for r in match['rounds']}, {'inferred'})

    def test_no_spike_action_leaves_the_sides_unknown_but_eliminations_still_count(self):
        made = self.match()
        for number in range(1, 5): made.eliminate(number, 'blue')
        match = made.build()
        self.assertEqual((sides(match), winners(match), match['rounds'][-1]['score']), ('????', 'AAAA', dict(A=4, B=0)))
        self.assertIn('unknown', match['team_evidence']['letters'])

    def test_a_defuser_shows_the_other_side_and_a_spike_carried_by_both_sides_is_unknown(self):
        made = self.match(); made.plant(3, 9); made.defuse(3, 0)
        self.assertEqual(sides(made.build()), 'AABB')
        made = self.played(); made.pickup(1, 9)
        self.assertEqual(sides(made.build()), '????')

    def test_recorded_roles_against_the_spike_side_make_that_round_unknown(self):
        made = self.played(); made.states(); made.pickup(3, 0)
        match = made.build()
        self.assertEqual(sides(match)[2], '?')
        self.assertIn(dict(what='side', round=3, reason='recorded roles and the spike side disagree'), match['team_evidence']['conflicts'])

    # --- winners and score ---
    def test_defuse_explosion_and_elimination_decide_a_round(self):
        made = self.match()
        made.plant(1, 0); made.defuse(1, 9)
        made.plant(2, 0); made.explode(2)
        made.eliminate(3, 'blue', spare=1); made.plant(3, 9); made.eliminate(4, 'red')
        made.kill(3, 9, 0, 9)
        match = made.build()
        self.assertEqual([(r['winner'], r['win_reason'], r['winner_source']) for r in match['rounds']],
                         [('B', 'defuse', 'inferred'), ('A', 'detonate', 'inferred'), (None, 'unknown', 'unknown'), ('B', 'elimination', 'inferred')])
        self.assertEqual([r['score'] for r in match['rounds']], [dict(A=0, B=1), dict(A=1, B=1), None, None])
        self.assertTrue(match['rounds'][2]['winner_unknown_because'])

    def test_attackers_who_die_after_the_plant_have_not_lost_yet(self):
        made = self.match(); made.plant(1, 0, second=5.5); made.eliminate(1, 'red'); made.explode(1)
        made.plant(2, 0, second=5.5); made.eliminate(2, 'red'); made.defuse(2, 9)
        made.plant(3, 9, second=5.5); made.eliminate(3, 'red')
        match = made.build()
        self.assertEqual([(r['winner'], r['win_reason']) for r in match['rounds'][:3]], [('A', 'detonate'), ('B', 'defuse'), ('B', 'elimination')])

    def test_the_side_that_is_empty_first_loses_when_everyone_dies(self):
        made = self.match(); made.pickup(1, 0); made.eliminate(1, 'blue', 6); made.eliminate(1, 'red', 8)
        self.assertEqual(winners(made.build())[0], 'A')

    def test_two_events_in_one_moment_decide_only_when_they_name_the_same_side(self):
        team = {0: 0, 1: 1}
        self.assertEqual((0, 'detonate', None), builder.rule_winner(0, [0, 1], team, [(500, 1)], [], 100, None, 500))
        self.assertEqual((None, None), builder.rule_winner(0, [0, 1], team, [(500, 0), (500, 1)], [], None, None, None)[:2])
        self.assertEqual((None, None), builder.rule_winner(None, [0, 1], team, [], [], 100, 500, None)[:2])

    def test_deaths_after_the_round_end_do_not_decide_it(self):
        made = self.match(); made.pickup(1, 0); made.eliminate(1, 'red', 16)
        self.assertEqual(winners(made.build())[0], '?')

    def test_a_player_who_left_does_not_keep_a_side_alive(self):
        made = self.match(); made.pickup(1, 0); made.absent = {9: (2, 3, 4)}; made.eliminate(2, 'blue')
        self.assertEqual(winners(made.build())[1], 'A')

    def test_a_living_player_with_an_unknown_team_blocks_the_elimination_rule(self):
        made = self.late(self.played(), 9)
        self.assertEqual(winners(made.build()), '????')

    def test_a_last_round_without_an_end_has_no_winner_and_no_score(self):
        made = self.match(); made.pickup(1, 0)
        for number in (1, 2, 3): made.eliminate(number, 'red')
        made.truncated = True; match = made.build()
        self.assertEqual((winners(match), match['rounds'][2]['score'], match['rounds'][3]['score']), ('BBB?', dict(A=0, B=3), None))

    def test_recorded_results_win_over_the_rules_and_a_difference_is_noted(self):
        made = self.played(); made.reports(); made.results(['blue', 'red', 'red', 'red'])
        match = made.build()
        self.assertEqual((winners(match), {r['winner_source'] for r in match['rounds']}), ('BAAA', {'recorded'}))
        self.assertEqual(match['rounds'][2]['rule_winner'], 'B')
        self.assertEqual((match['team_evidence']['recorded_winners'], match['team_evidence']['recorded_winners_equal_to_rules']), (4, 3))
        self.assertEqual([c['round'] for c in match['team_evidence']['conflicts'] if c['what'] == 'winner'], [3])

    def test_recorded_time_and_surrender_wins_are_kept_where_the_rules_see_nothing(self):
        for reason, text in (('timeExpired', 'time'), ('surrendered', 'surrender')):
            with self.subTest(reason):
                made = self.match(); made.pickup(1, 0); made.results(['blue'] * 4, reason=reason)
                match = made.build()
                self.assertEqual((winners(match), {r['win_reason'] for r in match['rounds']}, match['rounds'][-1]['score']), ('BBBB', {text}, dict(A=0, B=4)))

    def test_result_names_are_matched_to_teams_through_the_recorded_attacking_side(self):
        made = self.played(); made.results(['blue', 'red', 'blue', 'red'])
        match = made.build()
        self.assertEqual((match['team_evidence']['status'], match['team_evidence']['names'], winners(match)), ('inferred', dict(A='Red', B='Blue'), 'BABA'))

    def test_red_keeps_its_letter_when_it_defends_first(self):
        made = self.played(attackers=('blue', 'blue', 'red', 'red')); made.rows = [r for r in made.rows if r.get('function_name') != 'BombPickedUpRPC']; made.reports(); made.pickup(1, 9)
        match = made.build()
        self.assertEqual((teams(match), sides(match)), ('AAAAABBBBB', 'BBAA'))

    # --- spike actions and old decodes ---
    def test_spike_actions_become_events_and_a_missing_site_means_site_zero(self):
        made = self.match(); made.pickup(1, 0); made.plant(1, 0); made.explode(1); made.plant(2, 0, site=1); made.defuse(2, 9)
        made.rpc(made.at(4, 2), 'BombPickedUpRPC', dict(NewBombHolder=None))
        match = made.build()
        self.assertEqual([(e['kind'], e['player']) for e in match['events'] if e['kind'].startswith('Spike')],
                         [('SpikePickup', 0), ('SpikePlantStart', 0), ('SpikePlant', 0), ('SpikeExplode', 0), ('SpikePlantStart', 0), ('SpikePlant', 0), ('SpikeDefuseStart', 9), ('SpikeDefuse', 9)])
        self.assertEqual([(p['plant_site'], p['plant_site_source']) for p in match['spike_plants']], [(0, 'default omitted'), (1, 'recorded')])
        self.assertEqual(match['spike_events_without_player'], 1)

    def test_a_schema_8_export_gives_the_same_teams(self):
        made = self.played(); made.reports(); match = made.build(schema=8)
        self.assertEqual((teams(match), sides(match), winners(match)), ('AAAAABBBBB', 'AABB', 'BABA'))

    # --- the validator ---
    def test_the_last_frame_may_be_rounded_past_the_duration_by_a_millisecond(self):
        for late, fine in ((1, True), (2, False)):
            with self.subTest(late):
                made = self.played(); made.group(made.start[-1] + ROUND_MS - 1 + late, 26, '/Game/GameModes/Made/MadeGameState.MadeGameState_C', dict(StateRemainingTime=1))
                if fine: made.build()
                else: self.assertRaisesRegex(ValueError, 'event time bounds', made.build)

    def test_the_validator_rejects_changed_teams_sides_winners_and_scores(self):
        made = self.played(); made.reports(); made.build()
        def swap(data): data['players'][0]['team'], data['players'][9]['team'] = 'B', 'A'
        for name, edit in dict(team=swap, side=lambda d: d['rounds'][3].update(attackers='A'), winner=lambda d: d['rounds'][3].update(winner='B', score=dict(A=1, B=3)),
                               score=lambda d: d['rounds'][3].update(score=dict(A=9, B=0)), status=lambda d: d['team_evidence'].update(status='inferred'),
                               kill=lambda d: d['team_evidence'].update(cross_kills=0)).items():
            with self.subTest(name):
                saved = (made.base / 'match' / 'match-data.json').read_bytes()
                made.change(edit)
                with self.assertRaises(ValueError): made.validate()
                (made.base / 'match' / 'match-data.json').write_bytes(saved)
                made.change(lambda d: None); made.validate()


if __name__ == '__main__': unittest.main()
