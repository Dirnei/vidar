import { useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { ChevronLeft, Power } from 'lucide-react';
import type { Device } from '../types';
import { errorMessage, sendCommand } from '../api/client';
import { useRoom } from '../data/useRooms';
import { isUnreachable, isWeatherDevice, numberOf, summarizeRoom, valueOf } from '../home/roomSummary';
import { offCommand } from '../controls/deviceModel';
import { DeviceCard } from '../controls/DeviceCard';
import { GroupCard } from '../controls/GroupCard';
import { RoomControl } from '../room/RoomControl';
import { CapabilityIcon } from '../components/CapabilityIcon';

interface Reading {
  key: string;
  icon: string;
  value: string;
  label: string;
  tone?: 'heat' | 'problem';
}

/** The room's sensor readings as icon-plus-value; only what the room has a source for. */
function readingsOf(devices: Device[]): Reading[] {
  const reachable = devices.filter((d) => !isUnreachable(d));
  const summary = summarizeRoom(devices);
  const readings: Reading[] = [];

  if (summary.temperature !== null) {
    const t = summary.temperature.toFixed(1);
    readings.push({ key: 'temperature', icon: 'temperature', value: `${t}°`, label: `Temperature ${t} degrees` });
  }
  if (summary.heating) {
    const target = reachable.map((d) => numberOf(d, 'climate.target_temperature')).find((v) => v !== null);
    readings.push({
      key: 'heating', icon: 'heating', tone: 'heat',
      value: target != null ? `to ${target.toFixed(1)}°` : 'Heating',
      label: target != null ? `Heating to ${target.toFixed(1)} degrees` : 'Heating',
    });
  }
  // As with temperature, a weather station's humidity is the outdoor one.
  const humidity = reachable.filter((d) => !isWeatherDevice(d)).map((d) => numberOf(d, 'humidity')).filter((v): v is number => v !== null);
  if (humidity.length) {
    const h = Math.round(humidity.reduce((a, b) => a + b, 0) / humidity.length);
    readings.push({ key: 'humidity', icon: 'humidity', value: `${h}%`, label: `Humidity ${h} percent` });
  }
  for (const d of reachable) {
    const contact = valueOf(d, 'contact');
    if (typeof contact === 'boolean') {
      readings.push({
        key: `contact-${d.id}`, icon: 'contact', tone: contact ? undefined : 'problem',
        value: contact ? 'Closed' : 'Open', label: `${d.name} ${contact ? 'closed' : 'open'}`,
      });
    }
  }
  const motion = reachable.map((d) => valueOf(d, 'motion')).filter((v): v is boolean => typeof v === 'boolean');
  if (motion.length) {
    const moving = motion.some(Boolean);
    readings.push({ key: 'motion', icon: 'motion', value: moving ? 'Motion' : 'Clear', label: moving ? 'Motion detected' : 'No motion' });
  }
  return readings;
}

/** The room screen: its readings, the room control, and every device of the room as a card. */
export function RoomPage() {
  const { id } = useParams<{ id: string }>();
  const { room, devices, groups, loading, missing, reload } = useRoom(id);
  const [offError, setOffError] = useState<string | null>(null);

  if (loading) {
    return <div className="main-inner"><div className="page-loading">Loading…</div></div>;
  }

  const back = (
    <Link to="/" className="back-link">
      <ChevronLeft aria-hidden size={16} />Home
    </Link>
  );

  if (missing || !room) {
    return (
      <div className="main-inner">
        {back}
        <div className="empty-state"><p>This room does not exist any more.</p></div>
      </div>
    );
  }

  const readings = readingsOf(devices);
  // "All off" is for what burns power while nobody is there; it leaves blinds and heating alone.
  const offCommands = devices
    .filter((d) => !isUnreachable(d))
    .map((device) => ({ device, payload: offCommand(device) }))
    .filter((c) => c.payload !== null);

  async function allOff() {
    setOffError(null);
    const results = await Promise.allSettled(offCommands.map((c) => sendCommand(c.device.id, c.payload!)));
    const failed = results
      .map((r, i) => (r.status === 'rejected' ? `${offCommands[i].device.name}: ${errorMessage(r.reason)}` : null))
      .filter(Boolean);
    if (failed.length) setOffError(failed.join(' '));
    await reload();
  }

  return (
    <div className="main-inner">
      <div className="page-content">
        {back}
        <header className="room-header">
          <h1 className="page-title" style={{ marginBottom: 0 }}>{room.name}</h1>
          <button type="button" className="btn-secondary with-icon" onClick={allOff} disabled={offCommands.length === 0}>
            <Power aria-hidden size={18} />All off
          </button>
        </header>
        {offError && <div role="alert" className="pad-error">{offError}</div>}

        {readings.length > 0 && (
          <div className="readings">
            {readings.map((r) => (
              <span key={r.key} className={`reading${r.tone ? ` ${r.tone}` : ''}`} role="img" aria-label={r.label}>
                <CapabilityIcon capability={r.icon} size={22} />
                <span aria-hidden className="reading-value">{r.value}</span>
              </span>
            ))}
          </div>
        )}

        <RoomControl roomId={room.id} devices={devices} onChanged={reload} />

        {groups.length === 0 && devices.length === 0 ? (
          <div className="empty-state"><p>No devices in this room yet. Add them from Setup.</p></div>
        ) : (
          <div className="card-grid">
            {groups.map((g) => <GroupCard key={g.id} group={g} onChanged={reload} />)}
            {devices.map((d) => <DeviceCard key={d.id} device={d} onChanged={reload} />)}
          </div>
        )}
      </div>
    </div>
  );
}
