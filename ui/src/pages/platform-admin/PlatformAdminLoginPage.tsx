import { useState } from 'react';
import { usePlatformAdminAuth } from '../../hooks/usePlatformAdminAuth';
import { Shield, AlertCircle, Server } from 'lucide-react';
import { ThemeToggle } from '../../components/shared/ThemeToggle';

export function PlatformAdminLoginPage() {
  const { login } = usePlatformAdminAuth();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(false);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    setLoading(true);
    try {
      await login(email, password);
    } catch (err: any) {
      setError(err.message || 'Login failed');
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="relative min-h-screen flex bg-gray-50">
      <div className="absolute right-4 top-4 z-20">
        <ThemeToggle />
      </div>
      {/* Left panel - decorative */}
      <div className="hidden lg:flex lg:w-1/2 flex-col justify-center bg-gray-900 px-16">
          <div className="flex items-center gap-3 mb-8">
            <div className="w-12 h-12 bg-white/10 rounded-xl flex items-center justify-center border border-white/10">
              <Server size={24} className="text-brand-300" />
            </div>
            <div>
              <h2 className="text-xl font-bold text-white">Control Center</h2>
              <p className="text-sm text-gray-300">HospitalityOS Platform</p>
            </div>
          </div>
          <h1 className="text-4xl font-bold text-white leading-tight mb-4">
            Platform<br />Administration
          </h1>
          <p className="text-gray-300 text-lg max-w-md">
            Manage tenants, configure payment gateways, oversee platform operations, and monitor system health.
          </p>
          <div className="mt-12 space-y-4">
            {[
              { label: 'Tenant Management', desc: 'Onboard and manage organizations' },
              { label: 'Payment Gateways', desc: 'Configure payment providers per tenant' },
              { label: 'Audit & Compliance', desc: 'Full activity trail and oversight' },
            ].map(item => (
              <div key={item.label} className="flex items-center gap-3">
                <div className="w-8 h-8 bg-brand-500/20 rounded-lg flex items-center justify-center">
                  <Shield size={14} className="text-brand-300" />
                </div>
                <div>
                  <p className="text-sm font-medium text-white">{item.label}</p>
                  <p className="text-xs text-gray-300">{item.desc}</p>
                </div>
              </div>
            ))}
          </div>
      </div>

      {/* Right panel - form */}
      <div className="flex-1 flex items-center justify-center px-6">
        <div className="max-w-sm w-full">
          <div className="text-center mb-8 lg:text-left">
            <div className="w-14 h-14 bg-brand-100 rounded-2xl flex items-center justify-center mx-auto lg:mx-0 border border-brand-200 mb-4">
              <Shield size={28} className="text-brand-600" />
            </div>
            <h1 className="text-2xl font-bold text-gray-900">Sign in</h1>
            <p className="text-gray-600 mt-1 text-sm">Platform admin access required</p>
          </div>

          <form onSubmit={handleSubmit} className="space-y-4">
            {error && (
              <div className="flex items-center gap-2 p-3 bg-red-50 border border-red-200 rounded-xl text-red-700 text-sm">
                <AlertCircle size={16} />
                {error}
              </div>
            )}

            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Email</label>
              <input
                type="email"
                value={email}
                onChange={e => setEmail(e.target.value)}
                className="input-field"
                placeholder="admin@company.com"
                required
              />
            </div>

            <div>
              <label className="block text-sm font-medium text-gray-700 mb-1.5">Password</label>
              <input
                type="password"
                value={password}
                onChange={e => setPassword(e.target.value)}
                className="input-field"
                placeholder="Enter your password"
                required
              />
            </div>

            <button
              type="submit"
              disabled={loading}
              className="btn-primary w-full py-3"
            >
              {loading ? 'Authenticating...' : 'Access Control Center'}
            </button>
          </form>

          <p className="mt-6 text-center text-xs text-gray-500">
            Authorized personnel only. All actions are logged.
          </p>
        </div>
      </div>
    </div>
  );
}
