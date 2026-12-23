import assert from 'node:assert/strict';
import test from 'node:test';
import { parseNavigation, runLink } from '../src/store/useNavigation.ts';
import { nextOccurrence, scheduleWeekday } from '../src/utils/schedule.ts';

test('a run link round trips its ID without sharing search text, workspace options or a fragment', () => {
  const page = new URL('https://example.org/team/?view=work&tab=history&search=private#details');
  const id = 'id:1/2+3 & 4';
  const shared = new URL(runLink(id, page));
  assert.equal(shared.origin + shared.pathname, 'https://example.org/team/');
  assert.deepEqual([...shared.searchParams.keys()], ['view', 'run']);
  assert.equal(shared.hash, '');
  const route = parseNavigation(shared.searchParams);
  assert.equal(route.screen, 'work');
  assert.equal(route.runId, id);
  assert.equal(parseNavigation(new URLSearchParams('view=roster&run=x')).runId, null);
});

test('weekly previews use the saved zone and roll forward at the exact target minute', () => {
  const next = (from, weekday) => nextOccurrence('weekly', '09:00', new Date(from), weekday, 'America/New_York')?.toISOString();
  assert.equal(next('2026-04-01T12:59:59Z', 3), '2026-04-01T13:00:00.000Z');
  assert.equal(next('2026-04-01T13:00:00Z', 3), '2026-04-08T13:00:00.000Z');
  assert.equal(next('2026-04-05T02:00:00Z', 0), '2026-04-05T13:00:00.000Z');
  assert.equal(next('2026-03-06T12:00:00Z', 1), '2026-03-09T13:00:00.000Z');
  assert.equal(next('2026-04-01T13:00:00Z', 7), undefined);
  assert.equal(scheduleWeekday({ timezone: 'Asia/Tokyo', nextOccurrenceAt: '2026-04-04T18:00:00Z' }), 0);
});

test('preview honors skipped and repeated local hours and fractional offsets', () => {
  const zone = 'America/New_York';
  const gap = nextOccurrence('weekly', '02:30', new Date('2026-03-06T12:00:00Z'), 0, zone);
  assert.equal(gap.toISOString(), '2026-03-08T07:00:00.000Z');
  const repeat = nextOccurrence('hourly', '00:15', new Date('2026-11-01T05:45:23Z'), undefined, zone);
  assert.equal(repeat.toISOString(), '2026-11-01T06:15:00.000Z');
  const quarter = nextOccurrence('hourly', '00:15', new Date('2026-04-01T12:22:15Z'), undefined, 'Asia/Kathmandu');
  assert.equal(quarter.toISOString(), '2026-04-01T12:30:00.000Z');
});
