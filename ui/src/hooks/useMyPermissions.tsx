import { createContext, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { api } from '../lib/api';
import { useAuth } from './useAuth';

export interface TenantPermission {
  controller: string;
  action: string;
  httpMethod: string;
}

interface MyPermissionsState {
  permissions: TenantPermission[];
  loading: boolean;
  error: string | null;
  canAccessController: (controllers: string | readonly string[]) => boolean;
  canAccessAction: (controller: string, action: string, httpMethod?: string) => boolean;
}

const MyPermissionsContext = createContext<MyPermissionsState | null>(null);

export function MyPermissionsProvider({ children }: { children: ReactNode }) {
  const { token, user } = useAuth();
  const [permissions, setPermissions] = useState<TenantPermission[]>([]);
  const [loading, setLoading] = useState(!!token);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let active = true;
    if (!token || !user) {
      setPermissions([]);
      setError(null);
      setLoading(false);
      return () => { active = false; };
    }

    setLoading(true);
    setError(null);
    api.get<TenantPermission[]>('/user-access/my-permissions')
      .then(result => {
        if (active) setPermissions(result);
      })
      .catch((reason: unknown) => {
        if (active) {
          setPermissions([]);
          setError(reason instanceof Error ? reason.message : 'Could not load your workspace access.');
        }
      })
      .finally(() => {
        if (active) setLoading(false);
      });

    return () => { active = false; };
  }, [token, user?.tenantId]);

  const value = useMemo<MyPermissionsState>(() => {
    const readableControllers = new Set(
      permissions.filter(permission => permission.httpMethod === 'GET').map(permission => permission.controller),
    );
    const readableActions = new Set(
      permissions.map(permission => `${permission.controller}\u001f${permission.action}\u001f${permission.httpMethod.toUpperCase()}`),
    );

    return {
      permissions,
      loading,
      error,
      canAccessController: controllers => {
        const values = typeof controllers === 'string' ? [controllers] : controllers;
        return values.some(controller => readableControllers.has(controller));
      },
      canAccessAction: (controller, action, httpMethod = 'GET') =>
        readableActions.has(`${controller}\u001f${action}\u001f${httpMethod.toUpperCase()}`),
    };
  }, [permissions, loading, error]);

  return <MyPermissionsContext.Provider value={value}>{children}</MyPermissionsContext.Provider>;
}

export function useMyPermissions() {
  const context = useContext(MyPermissionsContext);
  if (!context) throw new Error('useMyPermissions must be used within MyPermissionsProvider');
  return context;
}
