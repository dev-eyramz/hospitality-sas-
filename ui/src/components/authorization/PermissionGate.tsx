import type { ReactNode } from 'react';
import { useMyPermissions } from '../../hooks/useMyPermissions';

export function PermissionGate({
  controllers,
  actions,
  children,
}: {
  controllers?: string | readonly string[];
  actions?: readonly { controller: string; action: string; httpMethod?: string }[];
  children: ReactNode;
}) {
  const { canAccessController, canAccessAction, loading, error } = useMyPermissions();

  if (loading) return <div role="status" className="p-6 text-center text-sm text-gray-500">Checking workspace access...</div>;
  if (error) {
    return <div role="alert" className="rounded-lg border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900">
      Workspace access could not be verified. Reload the page or sign in again.
    </div>;
  }
  const canAccess = actions
    ? actions.some(action => canAccessAction(action.controller, action.action, action.httpMethod))
    : controllers !== undefined && canAccessController(controllers);
  if (!canAccess) {
    return <div role="alert" className="rounded-lg border border-gray-200 bg-white p-6 text-sm text-gray-700">
      You do not have permission to open this workspace.
    </div>;
  }
  return <>{children}</>;
}
