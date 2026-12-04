import type { ReactNode } from 'react';
import { Lock } from 'lucide-react';
import { useEntitlements } from '../../hooks/useEntitlements';

export function ModuleAccessNotice({ moduleKey }: { moduleKey?: string }) {
  return (
    <div role="alert" className="max-w-2xl mx-auto mt-8 card p-8 text-center space-y-3">
      <div className="mx-auto w-12 h-12 rounded-full bg-amber-50 text-amber-700 flex items-center justify-center"><Lock size={22} /></div>
      <h2 className="text-lg font-semibold text-gray-900">Module not included in your subscription</h2>
      <p className="text-sm text-gray-600">This feature{moduleKey && <> (<code className="text-xs bg-gray-100 px-1 py-0.5 rounded-sm">{moduleKey}</code>)</>} is not enabled for your current plan. Contact your platform administrator or upgrade your subscription/add-ons to access it.</p>
      <p className="text-xs text-gray-400">API access is also enforced for this module.</p>
    </div>
  );
}

export function ModuleGate({ moduleKey, children }: { moduleKey?: string; children: ReactNode }) {
  const { loading, error, hasModule } = useEntitlements();
  if (!moduleKey) return <>{children}</>;
  if (loading) return <div className="p-6 text-sm text-gray-500">Checking subscription entitlements...</div>;
  if (error) {
    return (
      <div role="alert" className="max-w-2xl mx-auto mt-8 card p-8 text-center space-y-3">
        <h2 className="text-lg font-semibold text-gray-900">Unable to verify subscription access</h2>
        <p className="text-sm text-gray-600">This service is hidden until subscription entitlements can be checked. Please retry or contact your administrator.</p>
      </div>
    );
  }
  if (hasModule(moduleKey)) return <>{children}</>;
  return <ModuleAccessNotice moduleKey={moduleKey} />;
}
