import { useCallback, useEffect, useState } from 'react';
import type { Device, DeviceGroup, Room } from '../types';
import { getDevicesInRoom, getRoomGroups, getRooms } from '../api/client';
import { subscribeDeviceHealth, subscribeDeviceState, subscribePluginHealth, subscribeSseReconnect } from '../api/sse';
import { useCoalescedReload } from '../utils/coalesce';

/**
 * Runs `load` once and again whenever a device's state or health, or an integration's health,
 * changes. Bursts of events are folded into one reload at a time (see useCoalescedReload).
 */
export function useLiveReload(load: () => Promise<void>): void {
  const schedule = useCoalescedReload(load);
  useEffect(() => {
    void load();
    const unsubs = [
      subscribeDeviceState(() => schedule()),
      subscribeDeviceHealth(() => schedule()),
      subscribePluginHealth(() => schedule()),
      // Events may have been missed while the stream was down.
      subscribeSseReconnect(() => schedule()),
    ];
    return () => unsubs.forEach((u) => u());
  }, [load, schedule]);
}

export interface RoomsData {
  rooms: Room[];
  devicesByRoom: Record<string, Device[]>;
  groupsByRoom: Record<string, DeviceGroup[]>;
  loading: boolean;
  reload: () => Promise<void>;
}

/** Every room with its devices and groups, kept current. */
export function useRooms(): RoomsData {
  const [rooms, setRooms] = useState<Room[]>([]);
  const [devicesByRoom, setDevicesByRoom] = useState<Record<string, Device[]>>({});
  const [groupsByRoom, setGroupsByRoom] = useState<Record<string, DeviceGroup[]>>({});
  const [loading, setLoading] = useState(true);

  const reload = useCallback(async () => {
    const roomList = await getRooms();
    const [deviceEntries, groupEntries] = await Promise.all([
      Promise.all(roomList.map(async (r) => [r.id, await getDevicesInRoom(r.id)] as const)),
      Promise.all(roomList.map(async (r) => [r.id, await getRoomGroups(r.id)] as const)),
    ]);
    setRooms(roomList);
    setDevicesByRoom(Object.fromEntries(deviceEntries));
    setGroupsByRoom(Object.fromEntries(groupEntries));
    setLoading(false);
  }, []);

  useLiveReload(reload);
  return { rooms, devicesByRoom, groupsByRoom, loading, reload };
}

export interface RoomData {
  room: Room | null;
  devices: Device[];
  groups: DeviceGroup[];
  loading: boolean;
  /** True once loading has finished without finding the room. */
  missing: boolean;
  reload: () => Promise<void>;
}

/** One room with its devices and groups, kept current. */
export function useRoom(roomId: string | undefined): RoomData {
  const [room, setRoom] = useState<Room | null>(null);
  const [devices, setDevices] = useState<Device[]>([]);
  const [groups, setGroups] = useState<DeviceGroup[]>([]);
  const [loading, setLoading] = useState(true);

  const reload = useCallback(async () => {
    if (!roomId) return;
    const [roomList, deviceList, groupList] = await Promise.all([
      getRooms(), getDevicesInRoom(roomId), getRoomGroups(roomId),
    ]);
    setRoom(roomList.find((r) => r.id === roomId) ?? null);
    setDevices(deviceList);
    setGroups(groupList);
    setLoading(false);
  }, [roomId]);

  useLiveReload(reload);
  return { room, devices, groups, loading, missing: !loading && room === null, reload };
}
