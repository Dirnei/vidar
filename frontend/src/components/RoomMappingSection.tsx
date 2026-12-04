import React, { useCallback, useEffect, useState } from 'react';
import { getExternalRooms, getRooms, setRoomMapping } from '../api/client';
import type { ExternalRoom, Room } from '../types';

// Maps the rooms an integration reports from its external system onto Vidar rooms: pick an
// existing room, create a new one from the external name, or clear the mapping. Devices of a
// mapped room follow automatically. The section belongs to no particular integration - it shows
// for any application that has external rooms and stays away for all others.

const fieldLabelStyle: React.CSSProperties = {
  fontSize: 11,
  fontWeight: 600,
  color: 'var(--text-muted)',
  textTransform: 'uppercase',
  letterSpacing: '0.06em',
  display: 'block',
  marginBottom: 5,
};

const miniControlStyle: React.CSSProperties = {
  background: 'var(--bg-surface)',
  border: '1px solid var(--border-default)',
  borderRadius: 'var(--radius-sm)',
  padding: '6px 10px',
  color: 'var(--text-primary)',
  fontFamily: 'var(--font-body)',
  fontSize: 12,
  outline: 'none',
  flexShrink: 0,
};

function handleFocus(e: React.FocusEvent<HTMLInputElement>) {
  e.currentTarget.style.borderColor = 'var(--accent-primary)';
  e.currentTarget.style.boxShadow = '0 0 0 3px color-mix(in srgb, var(--accent-primary) 20%, transparent)';
}

function handleBlur(e: React.FocusEvent<HTMLInputElement>) {
  e.currentTarget.style.borderColor = 'var(--border-default)';
  e.currentTarget.style.boxShadow = 'none';
}

const CREATE_NEW_VALUE = '__create__';

function RoomMappingRow({ room, vidarRooms, onChanged }: {
  room: ExternalRoom;
  vidarRooms: Room[];
  onChanged: () => void;
}) {
  const [creating, setCreating] = useState(false);
  const [newName, setNewName] = useState(room.externalRoomName);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function apply(body: { vidarRoomId?: string | null; createRoomName?: string | null }) {
    setSaving(true);
    setError(null);
    try {
      await setRoomMapping({
        pluginId: room.pluginId,
        scope: room.scope,
        externalRoomId: room.externalRoomId,
        externalRoomName: room.externalRoomName,
        ...body,
      });
      setCreating(false);
      onChanged();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not update the room mapping');
    } finally {
      setSaving(false);
    }
  }

  function handleSelectChange(e: React.ChangeEvent<HTMLSelectElement>) {
    const value = e.target.value;
    if (value === CREATE_NEW_VALUE) {
      setNewName(room.externalRoomName);
      setCreating(true);
      return;
    }
    if (value === '') {
      void apply({ vidarRoomId: null, createRoomName: null });
      return;
    }
    void apply({ vidarRoomId: value });
  }

  function handleCreateSubmit(e: React.FormEvent) {
    e.preventDefault();
    if (!newName.trim()) return;
    void apply({ createRoomName: newName.trim() });
  }

  return (
    <div style={{
      display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap',
      background: 'var(--bg-hover)', border: '1px solid var(--border-default)',
      borderRadius: 'var(--radius-sm)', padding: '8px 12px',
    }}>
      <div style={{ minWidth: 0, flex: 1 }}>
        <div style={{ fontSize: 13, color: 'var(--text-primary)', fontWeight: 500 }}>{room.externalRoomName}</div>
        <div style={{ fontSize: 11, color: 'var(--text-muted)' }}>
          {room.vidarRoomName ? `→ ${room.vidarRoomName}` : 'Not mapped'}
        </div>
      </div>

      {creating ? (
        <form onSubmit={handleCreateSubmit} style={{ display: 'flex', gap: 6, alignItems: 'center', flexShrink: 0 }}>
          <input
            type="text"
            value={newName}
            onChange={e => setNewName(e.target.value)}
            aria-label="Name of the new room"
            style={{ ...miniControlStyle, width: 150 }}
            onFocus={handleFocus}
            onBlur={handleBlur}
            autoFocus
            disabled={saving}
          />
          <button
            type="submit"
            className="btn-primary"
            style={{ padding: '5px 10px', fontSize: 12, opacity: saving || !newName.trim() ? 0.5 : 1 }}
            disabled={saving || !newName.trim()}
          >
            Create
          </button>
          <button
            type="button"
            className="btn-secondary"
            style={{ padding: '5px 10px', fontSize: 12 }}
            onClick={() => setCreating(false)}
            disabled={saving}
          >
            Cancel
          </button>
        </form>
      ) : (
        <select
          value={room.vidarRoomId ?? ''}
          onChange={handleSelectChange}
          disabled={saving}
          aria-label={`Vidar room for ${room.externalRoomName}`}
          style={{ ...miniControlStyle, appearance: 'none' as const, width: 180 }}
        >
          <option value="">— Unmapped —</option>
          {vidarRooms.map(r => (
            <option key={r.id} value={r.id}>{r.name}</option>
          ))}
          <option value={CREATE_NEW_VALUE}>+ Create new room…</option>
        </select>
      )}

      {error && (
        <div role="alert" style={{ flexBasis: '100%', fontSize: 12, color: 'var(--accent-red)' }}>{error}</div>
      )}
    </div>
  );
}

export function RoomMappingSection({ pluginId, appName }: { pluginId: string; appName: string }) {
  const [rooms, setRooms] = useState<ExternalRoom[]>([]);
  const [vidarRooms, setVidarRooms] = useState<Room[]>([]);

  const load = useCallback(async () => {
    try {
      const external = await getExternalRooms(pluginId);
      setRooms(external);
      // The Vidar room list is only needed once there is something to map.
      if (external.length > 0) setVidarRooms(await getRooms());
    } catch {
      setRooms([]);
    }
  }, [pluginId]);

  useEffect(() => {
    void load();
  }, [load]);

  // Applications without external rooms show no such section.
  if (rooms.length === 0) return null;

  // Rooms of several instances of the external system (two controllers, say) are grouped.
  const byScope = new Map<string, ExternalRoom[]>();
  for (const room of rooms) {
    const list = byScope.get(room.scope);
    if (list) list.push(room);
    else byScope.set(room.scope, [room]);
  }

  return (
    <div style={{ marginTop: 14 }}>
      <div style={fieldLabelStyle}>Rooms</div>
      <div style={{ fontSize: 12, color: 'var(--text-muted)', marginBottom: 8 }}>
        Map each {appName} room to a Vidar room — devices in that room follow automatically.
      </div>
      <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
        {[...byScope.entries()].map(([scope, scoped]) => (
          <div key={scope}>
            {byScope.size > 1 && (
              <div style={{ fontSize: 11, color: 'var(--text-muted)', marginBottom: 6 }}>{scope}</div>
            )}
            <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
              {scoped.map(room => (
                <RoomMappingRow
                  key={`${room.scope}-${room.externalRoomId}`}
                  room={room}
                  vidarRooms={vidarRooms}
                  onChanged={load}
                />
              ))}
            </div>
          </div>
        ))}
      </div>
    </div>
  );
}
