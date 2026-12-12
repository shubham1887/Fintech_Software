import { useQuery } from '@tanstack/react-query';
import { getActiveWalletDefs } from '@/api/wallet.api';

/**
 * Whether DMT (money transfer) is switched on for this install.
 *
 * The switch is the DMT wallet itself: when the admin turns that wallet off on the Wallet screen,
 * the DMT name disappears from the app — menu entries, the dashboard's DMT link and provider
 * column, the DMT filter options and the "DMT Bal" report column. Turning the wallet back on
 * brings all of it back. The server menu (MenuService.IsDmtWalletActive) uses the same rule.
 *
 * A DMT wallet is one named "DMT" or "Money Transfer". Wallet/Select lists active wallets only,
 * so "no such wallet in the list" means switched off.
 *
 * Fail open: while loading, or when the wallet list cannot be read, DMT counts as ON — an
 * unreadable list must never make a live service vanish.
 */
export const DMT_NAME = /dmt|money\s*transfer/i;

export async function isDmtWalletActive(): Promise<boolean> {
  const wallets = await getActiveWalletDefs();
  if (!wallets) return true;
  return wallets.some((w) => DMT_NAME.test(w.name) || DMT_NAME.test(w.shortName));
}

export function useDmtEnabled(): boolean {
  const { data } = useQuery({
    queryKey: ['dmt-wallet-active'],
    queryFn: isDmtWalletActive,
    staleTime: 5 * 60_000,
  });
  return data ?? true;
}
