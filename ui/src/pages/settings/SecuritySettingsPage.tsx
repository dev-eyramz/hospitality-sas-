import { useState, useEffect, useCallback } from 'react';
import { ShieldCheck, ShieldOff, KeyRound, Link2, Unlink } from 'lucide-react';
import { api } from '../../lib/api';

interface MfaStatus {
  isEnabled: boolean;
  method: string | null;
  verifiedAt: string | null;
  remainingBackupCodes: number;
}

interface LinkedAccount {
  id: string;
  provider: string;
  email: string | null;
  linkedAt: string;
  lastLoginAt: string | null;
}

/// Self-service MFA/2FA enrollment + OAuth account linking. Talks
/// directly to MfaController / OAuthController (api/v1/auth/mfa,
/// api/v1/auth/oauth) — see those controllers' doc comments for the
/// enroll -> confirm -> backup-codes flow this mirrors.
export function SecuritySettingsPage() {
  const [status, setStatus] = useState<MfaStatus | null>(null);
  const [linked, setLinked] = useState<LinkedAccount[]>([]);
  const [loading, setLoading] = useState(true);

  // Enrollment flow state
  const [enrolling, setEnrolling] = useState(false);
  const [secret, setSecret] = useState<string | null>(null);
  const [provisioningUri, setProvisioningUri] = useState<string | null>(null);
  const [confirmCode, setConfirmCode] = useState('');
  const [backupCodes, setBackupCodes] = useState<string[] | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  // Disable flow state
  const [disabling, setDisabling] = useState(false);
  const [disablePassword, setDisablePassword] = useState('');

  const refresh = useCallback(async () => {
    setLoading(true);
    setError('');
    try {
      const [mfaResult, linkedResult] = await Promise.allSettled([
        api.get<MfaStatus>('/auth/mfa/status'),
        api.get<LinkedAccount[]>('/auth/oauth/accounts'),
      ]);

      if (mfaResult.status === 'fulfilled') {
        setStatus(mfaResult.value);
      } else {
        setStatus(null);
        setError(mfaResult.reason instanceof Error ? mfaResult.reason.message : 'Could not load security settings');
      }

      if (linkedResult.status === 'fulfilled') {
        setLinked(linkedResult.value);
      } else {
        setLinked([]);
        if (mfaResult.status === 'fulfilled') {
          setError(linkedResult.reason instanceof Error ? linkedResult.reason.message : 'Could not load connected sign-in providers');
        }
      }
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => { refresh(); }, [refresh]);

  const startEnroll = async () => {
    setError('');
    setBusy(true);
    try {
      const res = await api.post<{ secret: string; provisioningUri: string }>('/auth/mfa/enroll/totp', {});
      setSecret(res.secret);
      setProvisioningUri(res.provisioningUri);
      setEnrolling(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not start enrollment');
    } finally {
      setBusy(false);
    }
  };

  const confirmEnroll = async () => {
    setError('');
    setBusy(true);
    try {
      const res = await api.post<{ backupCodes: string[] }>('/auth/mfa/enroll/totp/confirm', { code: confirmCode });
      setBackupCodes(res.backupCodes);
      setEnrolling(false);
      setConfirmCode('');
      await refresh();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Invalid code');
    } finally {
      setBusy(false);
    }
  };

  const disable = async () => {
    setError('');
    setBusy(true);
    try {
      await api.post('/auth/mfa/disable', { currentPassword: disablePassword });
      setDisabling(false);
      setDisablePassword('');
      await refresh();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not disable MFA');
    } finally {
      setBusy(false);
    }
  };

  const regenerateBackupCodes = async () => {
    setBusy(true);
    try {
      const res = await api.post<{ backupCodes: string[] }>('/auth/mfa/backup-codes/regenerate', {});
      setBackupCodes(res.backupCodes);
      await refresh();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not regenerate backup codes');
    } finally {
      setBusy(false);
    }
  };

  const unlink = async (id: string) => {
    setError('');
    try {
      await api.delete(`/auth/oauth/accounts/${id}`);
      await refresh();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not unlink account');
    }
  };

  if (loading) return <div className="p-6 text-gray-500">Loading…</div>;

  return (
    <div className="max-w-2xl space-y-8">
      <div>
        <h1 className="text-2xl font-bold text-gray-900">Security</h1>
        <p className="text-sm text-gray-600 mt-1">Two-factor authentication and connected sign-in providers.</p>
      </div>

      {error && <div role="alert" className="bg-red-50 border border-red-200 text-red-700 px-4 py-3 rounded-lg text-sm">{error}</div>}

      {backupCodes && (
        <div className="bg-amber-50 border border-amber-200 rounded-lg p-4 space-y-3">
          <p className="text-sm font-medium text-amber-900">Save these backup codes now — they won't be shown again.</p>
          <div className="grid grid-cols-2 gap-2 font-mono text-sm">
            {backupCodes.map(c => <div key={c} className="bg-white rounded-sm px-3 py-1.5 border border-amber-200">{c}</div>)}
          </div>
          <button onClick={() => setBackupCodes(null)} className="text-sm text-amber-700 font-medium">I've saved these codes</button>
        </div>
      )}

      {/* MFA card */}
      <div className="card p-6 space-y-4">
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-3">
            {status?.isEnabled ? <ShieldCheck className="text-green-600" size={22} /> : <ShieldOff className="text-gray-400" size={22} />}
            <div>
              <h2 className="font-semibold text-gray-900">Authenticator app (TOTP)</h2>
              <p className="text-sm text-gray-500">
                {status?.isEnabled ? `Enabled${status.verifiedAt ? ' · ' + new Date(status.verifiedAt).toLocaleDateString() : ''} · ${status.remainingBackupCodes} backup codes left` : 'Not enabled'}
              </p>
            </div>
          </div>
          {status?.isEnabled ? (
            <button onClick={() => setDisabling(true)} className="btn-secondary text-sm">Disable</button>
          ) : (
            <button onClick={startEnroll} disabled={busy} className="btn-primary text-sm">Enable</button>
          )}
        </div>

        {status?.isEnabled && (
          <button onClick={regenerateBackupCodes} disabled={busy} className="flex items-center gap-2 text-sm text-brand-600 font-medium">
            <KeyRound size={16} /> Regenerate backup codes
          </button>
        )}

        {enrolling && (
          <div className="border-t pt-4 space-y-3">
            <p className="text-sm text-gray-600">Scan this into your authenticator app (Google Authenticator, Authy, 1Password, etc.), or enter the code manually:</p>
            <div className="bg-gray-50 rounded-lg p-3 font-mono text-sm break-all">{secret}</div>
            {provisioningUri && <p className="text-xs text-gray-400 break-all">{provisioningUri}</p>}
            <div className="flex gap-2">
              <input
                value={confirmCode}
                onChange={e => setConfirmCode(e.target.value)}
                placeholder="6-digit code"
                className="input-field flex-1"
                maxLength={6}
              />
              <button onClick={confirmEnroll} disabled={busy || confirmCode.length < 6} className="btn-primary">Confirm</button>
            </div>
          </div>
        )}

        {disabling && (
          <div className="border-t pt-4 space-y-3">
            <p className="text-sm text-gray-600">Enter your password to disable two-factor authentication.</p>
            <div className="flex gap-2">
              <input
                type="password"
                value={disablePassword}
                onChange={e => setDisablePassword(e.target.value)}
                placeholder="Current password"
                className="input-field flex-1"
              />
              <button onClick={disable} disabled={busy} className="btn-secondary">Confirm</button>
            </div>
          </div>
        )}
      </div>

      {/* Linked accounts card */}
      <div className="card p-6 space-y-4">
        <div className="flex items-center gap-3">
          <Link2 size={22} className="text-gray-400" />
          <div>
            <h2 className="font-semibold text-gray-900">Connected sign-in providers</h2>
            <p className="text-sm text-gray-500">Sign in with Google or Apple without a password.</p>
          </div>
        </div>
        {linked.length === 0 ? (
          <p className="text-sm text-gray-400">No providers connected.</p>
        ) : (
          <div className="space-y-2">
            {linked.map(a => (
              <div key={a.id} className="flex items-center justify-between bg-gray-50 rounded-lg px-4 py-3">
                <div>
                  <p className="text-sm font-medium text-gray-900">{a.provider}</p>
                  <p className="text-xs text-gray-500">{a.email ?? 'No email on file'} · linked {new Date(a.linkedAt).toLocaleDateString()}</p>
                </div>
                <button onClick={() => unlink(a.id)} className="text-sm text-red-600 flex items-center gap-1">
                  <Unlink size={14} /> Unlink
                </button>
              </div>
            ))}
          </div>
        )}
      </div>
    </div>
  );
}
