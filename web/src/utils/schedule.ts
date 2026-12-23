import type { ScheduleFrequency, ScheduleRecord } from '../types/domain';

export const weekdays = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];

export function scheduleWeekday(schedule: ScheduleRecord) {
  if (schedule.dayOfWeek != null) return schedule.dayOfWeek;
  const timeZone = schedule.timezone === 'Local' ? undefined : schedule.timezone;
  const day = new Date(schedule.nextOccurrenceAt).toLocaleDateString('en-US', { timeZone, weekday: 'long' });
  return weekdays.indexOf(day);
}

export function nextOccurrence(frequency: ScheduleFrequency, runAt: string, now = new Date(), dayOfWeek?: number, timezone?: string): Date | null {
  if (frequency === 'once') {
    const date = new Date(runAt);
    return date > now ? date : null;
  }
  if (!/^([01]\d|2[0-3]):[0-5]\d$/.test(runAt)) return null;
  const [hour, minute] = runAt.split(':').map(Number);
  const clock = new Intl.DateTimeFormat('en-US', {
    timeZone: timezone === 'Local' ? undefined : timezone, hourCycle: 'h23',
    year: 'numeric', month: 'numeric', day: 'numeric', hour: 'numeric', minute: 'numeric',
  });
  // Use UTC fields for wall-clock arithmetic so the browser's zone never shifts a saved recurrence.
  function wallTime(instant: number) {
    const parts = Object.fromEntries(clock.formatToParts(instant).map(part => [part.type, Number(part.value)]));
    return Date.UTC(parts.year, parts.month - 1, parts.day, parts.hour, parts.minute);
  }
  const current = Math.floor(now.getTime() / 60_000) * 60_000;
  if (frequency === 'hourly') {
    for (let next = current + 60_000; next <= current + 3_600_000 * 2; next += 60_000) {
      if (new Date(wallTime(next)).getUTCMinutes() === minute) return new Date(next);
    }
    return null;
  }
  const localNow = wallTime(current);
  const target = new Date(localNow);
  target.setUTCHours(hour, minute);
  if (frequency === 'weekly' && dayOfWeek != null) {
    if (!Number.isInteger(dayOfWeek) || dayOfWeek < 0 || dayOfWeek > 6) return null;
    target.setUTCDate(target.getUTCDate() + (dayOfWeek - target.getUTCDay() + 7) % 7);
  }
  if (target.getTime() <= localNow) {
    target.setUTCDate(target.getUTCDate() + (frequency === 'weekly' ? 7 : 1));
  }
  // Try the post-transition offset first (standard time for a repeated hour).
  const after = target.getTime() + 86_400_000;
  let instant = target.getTime() + after - wallTime(after);
  const difference = target.getTime() - wallTime(instant);
  if (difference !== 0) {
    instant += difference;
    // In a spring-forward gap the backend uses the first valid minute, not the shifted time.
    while (wallTime(instant - 60_000) >= target.getTime()) instant -= 60_000;
  }
  return new Date(instant);
}
