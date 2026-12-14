import { useCallback, useState } from 'react';
import type { Device } from '../types';
import { getDevices } from '../api/client';
import { useLiveReload } from './useRooms';

/** Every device, in a room or not, kept current. */
export function useDevices(): { devices: Device[]; loading: boolean } {
  const [devices, setDevices] = useState<Device[]>([]);
  const [loading, setLoading] = useState(true);

  const reload = useCallback(async () => {
    try {
      setDevices(await getDevices());
    } finally {
      setLoading(false);
    }
  }, []);

  useLiveReload(reload);
  return { devices, loading };
}
