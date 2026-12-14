import { Battery, Sun, UtilityPole, type LucideIcon } from 'lucide-react';
import type { EnergySummary } from '../types';

type Source = NonNullable<EnergySummary['mainSource']>;

const SOURCES: Record<Source, { icon: LucideIcon; name: string; said: string }> = {
  solar: { icon: Sun, name: 'Solar', said: 'The house is running on solar power' },
  battery: { icon: Battery, name: 'Battery', said: 'The house is running on the battery' },
  grid: { icon: UtilityPole, name: 'Grid', said: 'The house is running on power from the grid' },
};

/** Where most of the house's power comes from right now, as an icon with its name. */
export function MainSource({ source }: { source: EnergySummary['mainSource'] }) {
  const known = source ? SOURCES[source] : undefined;
  if (!source || !known) return null;
  const Icon = known.icon;
  return (
    <div className={`main-source ${source}`} role="img" aria-label={known.said}>
      <Icon aria-hidden size={20} strokeWidth={1.6} />
      {known.name}
    </div>
  );
}
