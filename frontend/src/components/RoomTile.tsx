import React from 'react';
import { Link } from 'react-router-dom';
import type { Room } from '../types';
import type { RoomSummary } from '../home/roomSummary';
import { CapabilityIcon } from './CapabilityIcon';

interface Props {
  room: Room;
  summary: RoomSummary;
}

const RUNNING: Record<string, { icon: string; label: string }> = {
  media: { icon: 'media', label: 'Media playing' },
  vacuum: { icon: 'vacuum', label: 'Vacuum cleaning' },
  fan: { icon: 'fan', label: 'Fan running' },
};

const PROBLEMS: Record<string, { icon: string; label: string }> = {
  contact: { icon: 'contact', label: 'Something is open' },
  unreachable: { icon: 'warning', label: 'A device is unreachable' },
};

/**
 * One room on home: its name, its temperature, and an icon for each thing that is active there.
 * Nothing is shown for what is quiet, and the tile keeps its size either way.
 */
export const RoomTile = React.memo(function RoomTile({ room, summary }: Props) {
  const lit = summary.lightsOn > 0;
  const lightsLabel = summary.lightsOn === 1 ? '1 light on' : `${summary.lightsOn} lights on`;

  return (
    <Link to={`/rooms/${room.id}`} className={`room-tile${lit ? ' lit' : ''}`}>
      <span className="room-tile-name">{room.name}</span>
      <span className="room-tile-temp">
        {summary.temperature !== null && (
          <span className="room-tile-temp-value">{summary.temperature.toFixed(1)}°</span>
        )}
        {summary.heating && (
          <span className="tile-icon heat" role="img" aria-label="Heating">
            <CapabilityIcon capability="heating" size={24} />
          </span>
        )}
      </span>
      <span className="room-tile-icons">
        {lit && (
          <span className="tile-icon light" role="img" aria-label={lightsLabel}>
            <CapabilityIcon capability="light" size={22} />
            {summary.lightsOn > 1 && <span aria-hidden className="tile-icon-count">{summary.lightsOn}</span>}
          </span>
        )}
        {summary.running.map((kind) => (
          <span key={kind} className="tile-icon" role="img" aria-label={RUNNING[kind].label}>
            <CapabilityIcon capability={RUNNING[kind].icon} size={22} />
          </span>
        ))}
        {summary.problems.map((kind) => (
          <span key={kind} className="tile-icon problem" role="img" aria-label={PROBLEMS[kind].label}>
            <CapabilityIcon capability={PROBLEMS[kind].icon} size={22} />
          </span>
        ))}
      </span>
    </Link>
  );
});
