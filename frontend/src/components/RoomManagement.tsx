import React, { useState } from 'react';
import type { Room } from '../types';
import { createRoom, errorMessage } from '../api/client';
import { CreateGroupModal } from './CreateGroupModal';

interface Props {
  rooms: Room[];
  onChanged: () => Promise<void>;
  onClose: () => void;
}

/** Adding a room and creating a group: rare work, so it lives behind its own entry on home. */
export function RoomManagement({ rooms, onChanged, onClose }: Props) {
  const [name, setName] = useState('');
  const [adding, setAdding] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [creatingGroup, setCreatingGroup] = useState(false);

  async function addRoom(e: React.FormEvent) {
    e.preventDefault();
    if (!name.trim()) return;
    setAdding(true);
    setError(null);
    try {
      await createRoom(name.trim());
      setName('');
      await onChanged();
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setAdding(false);
    }
  }

  if (creatingGroup) {
    return (
      <CreateGroupModal
        rooms={rooms}
        onConfirm={async () => { await onChanged(); onClose(); }}
        onCancel={() => setCreatingGroup(false)}
      />
    );
  }

  return (
    <div className="modal-overlay" onClick={(e) => e.target === e.currentTarget && onClose()}>
      <div className="modal-dialog" role="dialog" aria-modal="true" aria-label="Rooms and groups" style={{ width: 420 }}>
        <div className="modal-title">Rooms and groups</div>

        <form onSubmit={addRoom} style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
          <label className="form-label" htmlFor="new-room-name">Add a room</label>
          <div style={{ display: 'flex', gap: 10 }}>
            <input
              id="new-room-name"
              type="text"
              placeholder="Room name"
              value={name}
              onChange={(e) => setName(e.target.value)}
              style={{ flex: 1, minWidth: 0 }}
              autoFocus
            />
            <button type="submit" className="btn-primary" disabled={adding || !name.trim()}>Add room</button>
          </div>
          {error && <div role="alert" style={{ color: 'var(--problem)', fontSize: 13 }}>{error}</div>}
        </form>

        <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
          <span className="form-label">Control several devices as one</span>
          <button type="button" className="btn-secondary" onClick={() => setCreatingGroup(true)} disabled={rooms.length === 0}>
            Create a group
          </button>
        </div>

        <div style={{ display: 'flex', justifyContent: 'flex-end' }}>
          <button type="button" className="btn-secondary" onClick={onClose}>Close</button>
        </div>
      </div>
    </div>
  );
}
