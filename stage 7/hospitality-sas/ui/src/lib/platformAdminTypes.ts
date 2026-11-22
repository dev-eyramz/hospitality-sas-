export interface TenantSummary {
  id: string;
  name: string;
  subdomain: string;
  status: string;
  planTier: string;
  venueTypeDefault: string | null;
  venueCount: number;
  staffCount: number;
  createdAt: string;
}

export interface TenantDetail {
  id: string;
  name: string;
  subdomain: string;
  status: string;
  planTier: string;
  billingEmail: string | null;
  maxVenues: number | null;
  maxStaff: number | null;
  venueTypeDefault: string | null;
  createdAt: string;
}

export interface TenantUsage {
  tenantId: string;
  venueCount: number;
  maxVenues: number | null;
  staffCount: number;
  maxStaff: number | null;
  ordersLast30Days: number;
  asOf: string;
}

export interface FeatureFlag {
  featureKey: string;
  enabled: boolean;
  updatedAt: string;
}

export interface PlatformAdminSummary {
  id: string;
  email: string;
  isActive: boolean;
  createdAt: string;
}

export interface AuditEntry {
  id: number;
  tenantId: string | null;
  tableName: string;
  rowId: string | null;
  operation: string;
  actorAdminId: string | null;
  newData: string | null;
  occurredAt: string;
}

export interface PaymentGatewayConfig {
  id: string;
  provider: string;
  serviceLabel: string | null;
  apiUsername: string | null;
  hasApiPassword: boolean;
  hasXAuth: boolean;
  webhookUrl: string | null;
  isActive: boolean;
  createdAt: string;
}

export interface PlatformAdminUser {
  email: string;
  tokenType: string;
}

export interface IntegrationConfig {
  id: string;
  tenantId: string;
  integrationType: string;
  provider: string;
  configJson: Record<string, any>;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
}

// Platform subscription types
export interface SubscriptionPlan {
  id: string;
  planKey: string;
  displayName: string;
  description: string | null;
  monthlyPrice: number;
  annualPrice: number | null;
  currency: string;
  maxVenues: number | null;
  maxStaff: number | null;
}

export interface TenantSubscription {
  id: string;
  tenantId: string;
  tenantName: string;
  subdomain: string;
  planKey: string;
  planName: string;
  status: string;
  billingCycle: string;
  amount: number;
  currency: string;
  currentPeriodStart: string;
  currentPeriodEnd: string;
  cancelledAt: string | null;
  lastPaymentAt: string | null;
  tenantPaymentMethod: string | null;
  tenantPaymentPhone: string | null;
  createdAt: string;
}

export interface SubscriptionInvoice {
  id: string;
  subscriptionId: string;
  tenantId: string;
  amount: number;
  currency: string;
  status: string;
  paymentReference: string | null;
  paymentMethod: string | null;
  failureReason: string | null;
  dueDate: string;
  paidAt: string | null;
  createdAt: string;
}

export interface PlatformBillingConfig {
  id: string;
  provider: string;
  apiUsername: string;
  merchantCode: string;
  webhookUrl: string | null;
  isActive: boolean;
  updatedAt: string;
}
