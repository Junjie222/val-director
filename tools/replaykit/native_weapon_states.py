"""Bounded reduction of decoded native weapon-state observation edges.

The component's exact owner and role establish identity. Only a CurrentState
reference's decoded path supplies a name. Replay times are delivery/observation
edges, not native AuthStartWorldTime or a recovered animation playhead.
"""
from collections import Counter, defaultdict
import math
import re


STATE = '/Script/ShooterGame.EquippableStateMachineComponent'
ROLES = {'EquippableStateMachine': 'main_states', 'ZoomStateMachine': 'zoom_states'}
MAX_ROWS = 400_000
STATE_BASIS = ('Decoded CurrentState references on exact owner-matched EquippableStateMachine or '
               'ZoomStateMachine components; replay intervals use observation edges. '
               'AuthStartWorldTime stays in its native clock; no native animation playhead is recovered.')


def integer(value, minimum=0):
    return type(value) is int and minimum <= value < 2**31


def number(value):
    return type(value) in (int, float) and math.isfinite(value)


class NativeWeaponStates:
    def __init__(self, max_rows=MAX_ROWS):
        self.max_rows = max_rows
        self.counts = Counter()
        self.rows = defaultdict(list)
        self.components = {}
        self.component_owners = {}
        self.withheld = set()

    def observe(self, event, line_number):
        """Consume an original export row before GUID normalization drops paths."""
        if event.get('export_group_path') != STATE:
            return
        role = ROLES.get(event.get('object_path'))
        if role is None:
            self.counts['unmapped_state_machine_rows'] += 1
            return
        self.counts['native_state_rows'] += 1
        if self.counts['native_state_rows'] > self.max_rows:
            raise ValueError('native weapon-state rows exceed bounded reducer limit')
        actor, component = event.get('actor_net_guid'), event.get('object_net_guid')
        key = (actor, role)
        if not integer(actor, 1):
            self.counts['invalid_native_state_actor'] += 1
            return
        if (event.get('was_decoded') is not True or not integer(component, 1) or
                type(event.get('outer_net_guid')) is not int or event['outer_net_guid'] != actor):
            self.withheld.add(key)
            self.counts['unverified_native_state_identity'] += 1
            return
        previous = self.components.setdefault(key, component)
        owner = self.component_owners.setdefault(component, key)
        if previous != component or owner != key:
            self.withheld.update((key, owner))
            self.counts['ambiguous_native_state_component'] += 1
            return
        payload = event.get('payload')
        if not isinstance(payload, dict):
            self.withheld.add(key)
            self.counts['invalid_native_state_payload'] += 1
            return
        deleted = event.get('is_deleted') is True
        if not deleted and not any(k in payload for k in ('CurrentState', 'AuthStartWorldTime')):
            return
        fields = {}
        if deleted:
            fields.update(state_guid=0, state_path=None, name=None, auth_start_world_time=None)
        elif 'CurrentState' in payload:
            reference = payload['CurrentState']
            guid = reference.get('net_guid') if isinstance(reference, dict) else reference
            path = reference.get('path') if isinstance(reference, dict) else None
            if (not integer(guid) or path is not None and
                    (not isinstance(path, str) or len(path) > 1024) or guid == 0 and path not in (None, '')):
                self.withheld.add(key)
                self.counts['invalid_native_state_reference'] += 1
                return
            # Do not infer semantic names from a full path, suffix or another replay.
            name = path if path and re.fullmatch(r'[A-Za-z_][A-Za-z0-9_]{0,127}', path) else None
            fields.update(state_guid=guid, state_path=path, name=name)
        if not deleted and 'AuthStartWorldTime' in payload:
            clock = payload['AuthStartWorldTime']
            if not number(clock):
                self.withheld.add(key)
                self.counts['invalid_native_state_clock'] += 1
                return
            fields['auth_start_world_time'] = clock
        time, packet = event.get('time_ms'), event.get('packet_id')
        if not integer(time) or not integer(packet):
            self.withheld.add(key)
            self.counts['invalid_native_state_provenance'] += 1
            return
        self.rows[key].append(dict(time_ms=time, packet=packet, event_line=line_number,
                                  component_guid=component, deleted=deleted, fields=fields))

    def for_weapon(self, actor, spawn_ms, close_ms, close_observation=None):
        result = {role: [] for role in ROLES.values()}
        for role in result:
            key = (actor, role)
            if key in self.withheld:
                self.counts['withheld_native_state_channels'] += 1
                continue
            observations = self.rows.get(key, [])
            if any(row['time_ms'] < spawn_ms or row['time_ms'] > close_ms for row in observations):
                self.counts['outside_native_state_lifetime'] += 1
                continue
            current = {}
            at_time = {}
            for row in sorted(observations, key=lambda r: (r['time_ms'], r['packet'], r['event_line'])):
                fields = row['fields']
                # A new state's absent native clock is unknown, not the old state's clock.
                if 'state_guid' in fields and fields['state_guid'] != current.get('state_guid'):
                    current['auth_start_world_time'] = None
                current.update(fields)
                if 'state_guid' not in current or row['time_ms'] >= close_ms:
                    continue
                at_time[row['time_ms']] = dict(current, start_ms=row['time_ms'],
                    component_guid=row['component_guid'], packet=row['packet'], event_line=row['event_line'],
                    observation_basis='native component deletion' if row['deleted'] else 'decoded state observation')
            edges = []
            identity = lambda row: tuple(row.get(k) for k in ('state_guid', 'state_path', 'auth_start_world_time'))
            for _, row in sorted(at_time.items()):
                if not edges or identity(row) != identity(edges[-1]):
                    edges.append(row)
            for index, row in enumerate(edges):
                following = edges[index + 1] if index + 1 < len(edges) else None
                row['end_ms_exclusive'] = following['start_ms'] if following else close_ms
                row['end_basis'] = ('next decoded state observation' if following else
                    'right-censored at native actor close' if close_observation else
                    'right-censored at export duration + 1')
                end = following or close_observation or {}
                row['end_event_line'] = end.get('event_line')
                row['end_packet'] = end.get('packet')
                row.setdefault('auth_start_world_time', None)
            result[role] = edges
        result['reloads'] = [dict(start_ms=row['start_ms'], end_ms_exclusive=row['end_ms_exclusive'],
            fxc=None, source='native ReloadState observation window; no FXC or animation timing inferred',
            end_basis=row['end_basis'], state_guid=row['state_guid'], component_guid=row['component_guid'],
            event_line=row['event_line'], end_event_line=row['end_event_line'])
            for row in result['main_states'] if row['name'] == 'ReloadState']
        return result
