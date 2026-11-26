import { useState } from 'react';
import { usePlatformAdminAuth } from '../../hooks/usePlatformAdminAuth';
import { Shield, AlertCircle, Server } from 'lucide-react';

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
    <div className="min-h-screen flex" style={{ background: 'linear-gradient(135deg, #0f172a 0%, #1e1b4b 50%, #312e81 100%)' }}>
      {/* Left panel - decorative */}
      <div className="hidden lg:flex lg:w-1/2 flex-col justify-center px-16 relative overflow-hidden">
        <div className="absolute inset-0 opacity-10">
          <div className="absolute top-20 left-20 w-72 h-72 bg-indigo-500 rounded-full blur-3xl" />
          <div className="absolute bottom-20 right-20 w-96 h-96 bg-violet-500 rounded-full blur-3xl" />
        </div>
        <div className="relative z-10">
          <div className="flex items-center gap-3 mb-8">
            <div className="w-12 h-12 bg-white/10 backdrop-blur-sm rounded-xl flex items-center justify-center border border-white/20">
              <Server size={24} className="text-indigo-300" />
            </div>
            <div>
              <h2 className="text-xl font-bold text-white">Control Center</h2>
              <p className="text-sm text-indigo-300">HospitalityOS Platform</p>
            </div>
          </div>
          <h1 className="text-4xl font-bold text-white leading-tight mb-4">
            Platform<br />Administration
          </h1>
          <p className="text-indigo-300/80 text-lg max-w-md">
            Manage tenants, configure payment gateways, oversee platform operations, and monitor system health.
          </p>
          <div className="mt-12 space-y-4">
            {[
              { label: 'Tenant Management', desc: 'Onboard and manage organizations' },
              { label: 'Payment Gateways', desc: 'Configure payment providers per tenant' },
              { label: 'Audit & Compliance', desc: 'Full activity trail and oversight' },
            ].map(item => (
              <div key={item.label} className="flex items-center gap-3">
                <div className="w-8 h-8 bg-indigo-500/20 rounded-lg flex items-center justify-center">
                  <Shield size={14} className="text-indigo-400" />
                </div>
                <div>
                  <p className="text-sm font-medium text-white">{item.label}</p>
                  <p className="text-xs text-indigo-400/70">{item.desc}</p>
                </div>
              </div>
            ))}
          </div>
        </div>
      </div>

      {/* Right panel - form */}
      <div className="flex-1 flex items-center justify-center px-6">
        <div className="max-w-sm w-full">
          <div className="text-center mb-8 lg:text-left">
            <div className="w-14 h-14 bg-indigo-500/20 backdrop-blur-sm rounded-2xl flex items-center justify-center mx-auto lg:mx-0 border border-indigo-400/20 mb-4">
              <Shield size={28} className="text-indigo-300" />
            </div>
            <h1 className="text-2xl font-bold text-white">Sign in</h1>
            <p className="text-slate-400 mt-1 text-sm">Platform admin access required</p>
          </div>

          <form onSubmit={handleSubmit} className="space-y-4">
            {error && (
              <div className="flex items-center gap-2 p-3 bg-red-500/10 border border-red-500/20 rounded-xl text-red-300 text-sm">
                <AlertCircle size={16} />
                {error}
              </div>
            )}

            <div>
              <label className="block text-sm font-medium text-slate-300 mb-1.5">Email</label>
              <input
                type="email"
                value={email}
                onChange={e => setEmail(e.target.value)}
                className="w-full px-3.5 py-2.5 bg-white/5 border border-white/10 rounded-xl text-white placeholder-slate-500 focus:outline-hidden focus:ring-2 focus:ring-indigo-500 focus:border-transparent transition"
                placeholder="admin@company.com"
                required
              />
            </div>

            <div>
              <label className="block text-sm font-medium text-slate-300 mb-1.5">Password</label>
              <input
                type="password"
                value={password}
                onChange={e => setPassword(e.target.value)}
                className="w-full px-3.5 py-2.5 bg-white/5 border border-white/10 rounded-xl text-white placeholder-slate-500 focus:outline-hidden focus:ring-2 focus:ring-indigo-500 focus:border-transparent transition"
                placeholder="Enter your password"
                required
              />
            </div>

            <button
              type="submit"
              disabled={loading}
              className="w-full py-2.5 bg-indigo-600 hover:bg-indigo-500 text-white font-medium rounded-xl transition-colors disabled:opacity-50 shadow-lg shadow-indigo-900/30"
            >
              {loading ? 'Authenticating...' : 'Access Control Center'}
            </button>
          </form>

          <p className="mt-6 text-center text-xs text-slate-500">
            Authorized personnel only. All actions are logged.
          </p>
        </div>
      </div>
    </div>
  );
}
