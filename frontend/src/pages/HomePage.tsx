import { useMemo, useState } from 'react';
import { Menu } from 'lucide-react';
import { useRooms } from '../data/useRooms';
import { outdoorTemperature, summarizeRoom } from '../home/roomSummary';
import { RoomTile } from '../components/RoomTile';
import { RoomManagement } from '../components/RoomManagement';
import { CapabilityIcon } from '../components/CapabilityIcon';
import { useNavMenu } from '../components/navMenu';
import { UnreachableChip } from '../components/TabNav';
import { LiveChargingNotices } from '../components/ChargingNotices';

/**
 * Home answers "how is the house": one tile per room and the outdoor temperature. Nothing here
 * is a device; a room's tile leads to the room, where the controls are.
 */
export function HomePage() {
  const { rooms, devicesByRoom, loading, reload } = useRooms();
  const [managing, setManaging] = useState(false);
  const { openMenu } = useNavMenu();

  const ordered = useMemo(
    () => [...rooms].sort((a, b) => (b.isHome ? 1 : 0) - (a.isHome ? 1 : 0)),
    [rooms],
  );
  const outdoor = useMemo(
    () => outdoorTemperature(Object.values(devicesByRoom).flat()),
    [devicesByRoom],
  );

  if (loading) {
    return <div className="main-inner"><div className="page-loading">Loading…</div></div>;
  }

  return (
    <div className="main-inner">
      <div className="page-content">
        <header className="home-header">
          <h1 className="page-title" style={{ marginBottom: 0 }}>Home</h1>
          <div className="home-header-side">
            {outdoor !== null && (
              <div className="outdoor">
                <CapabilityIcon capability="weather" size={26} />
                <span className="outdoor-value">{outdoor.toFixed(1)}°</span>
                <span>outside</span>
              </div>
            )}
            <button type="button" className="btn-secondary only-desktop" onClick={() => setManaging(true)}>
              Edit rooms
            </button>
            <button type="button" className="icon-button only-mobile" aria-label="Menu" onClick={openMenu}>
              <Menu aria-hidden size={20} />
            </button>
          </div>
        </header>

        {/* On a phone there is no sidebar to carry the unreachable indicator. */}
        <div className="only-mobile home-indicator"><UnreachableChip /></div>

        <LiveChargingNotices />

        {ordered.length === 0 ? (
          <div className="empty-state">
            <p>No rooms yet. Add the first one to place devices in it.</p>
            <button type="button" className="btn-primary" onClick={() => setManaging(true)}>Add a room</button>
          </div>
        ) : (
          <div className="room-grid">
            {ordered.map((room) => (
              <RoomTile key={room.id} room={room} summary={summarizeRoom(devicesByRoom[room.id] ?? [])} />
            ))}
          </div>
        )}

        {ordered.length > 0 && (
          <button type="button" className="btn-secondary only-mobile home-manage" onClick={() => setManaging(true)}>
            Edit rooms
          </button>
        )}

        {managing && <RoomManagement rooms={rooms} onChanged={reload} onClose={() => setManaging(false)} />}
      </div>
    </div>
  );
}
