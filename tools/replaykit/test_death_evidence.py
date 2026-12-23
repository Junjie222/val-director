"""Strict source-identity death bridges using tiny decoded event fixtures."""
import copy
import unittest

import build_stream_match


class DeathEvidenceTests(unittest.TestCase):
    def setUp(self):
        self.idx = {7000+i: i for i in range(10)}
        self.ps = {guid: 17000+i for guid, i in self.idx.items()}
        self.killer, self.victim = 7001, 7002

    def envelope(self, time_ms=1000, victim=None, offset=1234):
        return dict(time_ms=time_ms, words=[self.killer, self.victim if victim is None else victim],
                    source_chunk_offset=offset)

    def rpc(self, time_ms=1005, victim=None, line=11):
        return (time_ms, self.killer, dict(KillerCharacter=self.killer,
            KilledCharacter=self.victim if victim is None else victim, MultikillLevel=1,
            _source_event_line=line, _source_packet_id=line+100))

    def fatal(self, time_ms=1006, victim=None, line=21, kind='point'):
        return (time_ms, self.victim if victim is None else victim,
            dict(DamageKilledTarget=True, KillCreditPlayerState=self.ps[self.killer],
                 DamagerPlayerState=self.ps[self.killer], RegionalDamage='regional_damage__headshot',
                 DamagedBone='head', IsWallPenetration=True, EquippableUsed={'NetGuid': 42},
                 _source_event_line=line, _source_packet_id=line+100), kind)

    def correlate(self, envelopes, rpcs, damage):
        helper = getattr(build_stream_match, 'correlate_death_evidence', None)
        self.assertIsNotNone(helper, 'generic death bridge must correlate explicit envelope/fatal source evidence')
        return helper(envelopes, rpcs, damage, self.idx, self.ps)

    def test_three_honest_fallback_deaths_preserve_native_fatal_fields_and_timestamps(self):
        envelopes = [self.envelope(time_ms=t, victim=7002+i, offset=1234+i)
                     for i, t in enumerate((1000, 2000, 3000))]
        damage = [self.fatal(time_ms=t, victim=7002+i, line=21+i)
                  for i, t in enumerate((1004, 2007, 3030))]
        original = copy.deepcopy(damage)
        rows = self.correlate(envelopes, [], damage)
        self.assertEqual(len(rows), 3)
        self.assertEqual([r['time_ms'] for r in rows], [1004, 2007, 3030])
        for i, row in enumerate(rows):
            self.assertEqual((row['killer_guid'], row['victim_guid']), (self.killer, 7002+i))
            self.assertIsNone(row['rpc_payload'])
            self.assertEqual(row['fatal_damage'], original[i])
            self.assertEqual(row['envelope'], envelopes[i])
            self.assertEqual(row['evidence']['basis'], 'envelope_fatal_damage')
            self.assertIsNone(row['evidence']['rpc'])
            self.assertEqual(row['evidence']['envelope']['source_chunk_offset'], 1234+i)
            self.assertEqual(row['evidence']['fatal_damage']['event_line'], 21+i)
            self.assertEqual(row['evidence']['fatal_damage']['packet_id'], 121+i)
            self.assertEqual(row['fatal_damage'][2]['RegionalDamage'], 'regional_damage__headshot')
            self.assertEqual(row['fatal_damage'][2]['DamagedBone'], 'head')
            self.assertTrue(row['fatal_damage'][2]['IsWallPenetration'])
        self.assertEqual(damage, original)

    def test_actual_rpc_uses_rpc_time_and_preserves_exact_receipt_pointers(self):
        envelope, rpc, fatal = self.envelope(), self.rpc(), self.fatal()
        # Native RPC is the killer identity evidence; fallback's stricter native
        # damager==credit condition must not be invented for this path.
        fatal[2]['DamagerPlayerState'] = self.ps[7003]
        row, = self.correlate([envelope], [rpc], [fatal])
        self.assertEqual(row['time_ms'], rpc[0])
        self.assertEqual(row['rpc_payload'], rpc[2])
        self.assertEqual(row['fatal_damage'], fatal)
        self.assertEqual(row['evidence'], dict(basis='rpc_envelope_fatal_damage',
            envelope=dict(index=0, time_ms=1000, killer_guid=self.killer, victim_guid=self.victim,
                          source_chunk_offset=1234),
            rpc=dict(time_ms=1005, actor_guid=self.killer, event_line=11, packet_id=111),
            fatal_damage=dict(time_ms=1006, victim_guid=self.victim, event_line=21, packet_id=121,
                kind='point', kill_credit_player_state=self.ps[self.killer], damager_player_state=self.ps[7003],
                regional_damage='regional_damage__headshot', bone='head')))

    def test_rpc_path_prefers_one_point_over_base_without_losing_native_fields(self):
        point, base = self.fatal(), self.fatal(time_ms=1005, line=22, kind='base')
        row, = self.correlate([self.envelope()], [self.rpc()], [base, point])
        self.assertEqual(row['fatal_damage'], point)

    def test_rpc_path_accepts_one_base_only_when_no_point_fatal_exists(self):
        base = self.fatal(kind='base')
        base[2].pop('RegionalDamage')
        row, = self.correlate([self.envelope()], [self.rpc()], [base])
        self.assertEqual(row['fatal_damage'], base)
        self.assertEqual(row['evidence']['fatal_damage']['kind'], 'base')
        self.assertIsNone(row['evidence']['fatal_damage']['regional_damage'])

    def test_two_point_fatals_are_ambiguous_even_when_one_is_nearer_to_rpc(self):
        with self.assertRaises(ValueError):
            self.correlate([self.envelope()], [self.rpc()], [self.fatal(time_ms=1005), self.fatal(time_ms=1054, line=22)])

    def test_two_base_fatals_are_ambiguous_when_rpc_has_no_point_fatal(self):
        with self.assertRaises(ValueError):
            self.correlate([self.envelope()], [self.rpc()], [self.fatal(kind='base'), self.fatal(time_ms=1007, line=22, kind='base')])

    def test_duplicate_or_distinct_rpc_rows_are_never_deduplicated_or_picked_by_nearest(self):
        for second in [self.rpc(), self.rpc(time_ms=1049, line=12)]:
            with self.subTest(second_time=second[0]):
                with self.assertRaises(ValueError):
                    self.correlate([self.envelope()], [self.rpc(), second], [self.fatal()])

    def test_fallback_requires_both_native_credit_and_damager_to_equal_joined_killer(self):
        for field in ('KillCreditPlayerState', 'DamagerPlayerState'):
            with self.subTest(field=field):
                fatal = self.fatal()
                fatal[2][field] = self.ps[7003]
                with self.assertRaises(ValueError):
                    self.correlate([self.envelope()], [], [fatal])

    def test_fallback_requires_exact_victim_instead_of_only_kill_credit(self):
        with self.assertRaises(ValueError):
            self.correlate([self.envelope()], [], [self.fatal(victim=7003)])

    def test_missing_fatal_cannot_be_fabricated_from_rpc_or_envelope(self):
        for rpcs in ([], [self.rpc()]):
            with self.subTest(has_rpc=bool(rpcs)):
                with self.assertRaises(ValueError):
                    self.correlate([self.envelope()], rpcs, [])

    def test_fallback_requires_decoded_nonempty_regional_damage(self):
        for value in (None, ''):
            with self.subTest(value=value):
                fatal = self.fatal()
                fatal[2]['RegionalDamage'] = value
                with self.assertRaises(ValueError):
                    self.correlate([self.envelope()], [], [fatal])

    def test_fatal_flag_requires_native_boolean_true(self):
        for flag in (False, 1, 'true', None):
            for rpcs in ([], [self.rpc()]):
                with self.subTest(flag=flag, has_rpc=bool(rpcs)):
                    fatal = self.fatal()
                    fatal[2]['DamageKilledTarget'] = flag
                    with self.assertRaises(ValueError):
                        self.correlate([self.envelope()], rpcs, [fatal])

    def test_duplicate_envelope_death_cannot_reuse_one_fatal_observation(self):
        envelopes = [self.envelope(), self.envelope(offset=1235)]
        with self.assertRaises(ValueError):
            self.correlate(envelopes, [], [self.fatal()])

    def test_native_fatal_cannot_be_reused_by_two_separate_rpc_deaths(self):
        envelopes = [self.envelope(), self.envelope(time_ms=1100, offset=1235)]
        rpcs = [self.rpc(time_ms=1001), self.rpc(time_ms=1101, line=12)]
        with self.assertRaises(ValueError):
            self.correlate(envelopes, rpcs, [self.fatal(time_ms=1051)])

    def test_every_native_kill_rpc_requires_an_identity_matching_envelope(self):
        with self.assertRaises(ValueError):
            self.correlate([], [self.rpc()], [self.fatal()])
        with self.assertRaises(ValueError):
            self.correlate([self.envelope()], [self.rpc(victim=7003)], [self.fatal()])
        with self.assertRaises(ValueError):
            self.correlate([self.envelope()], [self.rpc(), self.rpc(victim=7003, line=12)], [self.fatal()])

    def test_rpc_actor_must_equal_envelope_and_payload_killer(self):
        _, _, payload = self.rpc()
        with self.assertRaises(ValueError):
            self.correlate([self.envelope()], [(1005, 7003, payload)], [self.fatal()])

    def test_envelope_killer_and_victim_must_both_be_primary(self):
        for words in ([9999, self.victim], [self.killer, 9999], [self.killer], [self.killer, self.victim, 7003]):
            with self.subTest(words=words):
                envelope = self.envelope()
                envelope['words'] = words
                with self.assertRaises(ValueError):
                    self.correlate([envelope], [], [self.fatal()])

    def test_fallback_cannot_join_an_unrelated_old_fatal_by_nearest_time(self):
        with self.assertRaises(ValueError):
            self.correlate([self.envelope(time_ms=2000)], [], [self.fatal(time_ms=1006)])

    def test_fallback_never_deduplicates_two_equal_point_rows(self):
        fatal = self.fatal()
        with self.assertRaises(ValueError):
            self.correlate([self.envelope()], [], [fatal, copy.deepcopy(fatal)])

    def test_fallback_point_window_includes_zero_and_fifty_ms_only(self):
        for time_ms in (1000, 1050):
            with self.subTest(time_ms=time_ms):
                row, = self.correlate([self.envelope()], [], [self.fatal(time_ms=time_ms)])
                self.assertEqual(row['time_ms'], time_ms)
        for time_ms in (999, 1051):
            with self.subTest(time_ms=time_ms):
                with self.assertRaises(ValueError):
                    self.correlate([self.envelope()], [], [self.fatal(time_ms=time_ms)])

    def test_rpc_window_includes_fifty_ms_but_rpc_before_envelope_is_not_consumed(self):
        row, = self.correlate([self.envelope()], [self.rpc(time_ms=1050)], [self.fatal(time_ms=1051)])
        self.assertEqual(row['time_ms'], 1050)
        with self.assertRaises(ValueError):
            self.correlate([self.envelope()], [self.rpc(time_ms=999)], [self.fatal()])

    def test_missing_rpc_fallback_cannot_use_base_damage(self):
        with self.assertRaises(ValueError):
            self.correlate([self.envelope()], [], [self.fatal(kind='base')])


    def test_with_a_list_for_odd_deaths_the_others_are_kept_and_each_odd_one_has_a_reason(self):
        good=self.envelope();odd=[]
        rows=build_stream_match.correlate_death_evidence([good,self.envelope(time_ms=2000,victim=7003,offset=1235),dict(time_ms=3000,words=[9999,7004],source_chunk_offset=1236)],
            [self.rpc()],[self.fatal()],self.idx,self.ps,odd)
        self.assertEqual([(r['victim_guid'],r['time_ms']) for r in rows],[(self.victim,1005)])
        self.assertEqual([(x['envelope_index'],x['time_ms'],x['words'][1]) for x in odd],[(1,2000,7003),(2,3000,7004)])
        self.assertIn('native fatal observation',odd[0]['reason']);self.assertIn('unknown primary pawn',odd[1]['reason'])


if __name__ == '__main__':
    unittest.main()
