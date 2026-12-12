import { useEffect, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { FileText, RotateCcw, ShieldCheck, type LucideIcon } from 'lucide-react';
import { getConfig, type LegalConfig } from '@/lib/runtimeConfig';
import { useBrand } from '@/theme/BrandProvider';

/**
 * Built-in legal pages for the public website: Privacy Policy, Terms & Conditions and
 * Refund & Cancellation Policy. They render at /privacy-policy, /terms-and-conditions and
 * /refund-policy (plus a few short aliases) whenever the Website Builder has no published
 * page with that slug, so a client can still replace any of them with their own copy.
 *
 * Business details come from config.json → "legal". A blank field shows a highlighted
 * placeholder, so a missing detail is obvious instead of silently empty.
 */

export type LegalKey = 'privacy' | 'terms' | 'refund';

interface LegalMeta {
  key: LegalKey;
  slug: string;
  title: string;
  icon: LucideIcon;
}

export const LEGAL_PAGES: LegalMeta[] = [
  { key: 'privacy', slug: 'privacy-policy', title: 'Privacy Policy', icon: ShieldCheck },
  { key: 'terms', slug: 'terms-and-conditions', title: 'Terms & Conditions', icon: FileText },
  { key: 'refund', slug: 'refund-policy', title: 'Refund & Cancellation Policy', icon: RotateCcw },
];

/** Every URL segment that opens a legal page, aliases included (lower-case). */
const SLUG_TO_KEY: Record<string, LegalKey> = {
  'privacy-policy': 'privacy',
  privacypolicy: 'privacy',
  'privacypolicy.htm': 'privacy',
  privacy: 'privacy',
  'terms-and-conditions': 'terms',
  terms: 'terms',
  tnc: 'terms',
  'tnc.htm': 'terms',
  'terms-of-use': 'terms',
  'refund-policy': 'refund',
  refundpolicy: 'refund',
  'refundpolicy.htm': 'refund',
  refund: 'refund',
  'cancellation-policy': 'refund',
};

export function legalKeyForSlug(slug: string | undefined): LegalKey | undefined {
  return slug ? SLUG_TO_KEY[slug.toLowerCase()] : undefined;
}

/* ------------------------------------------------------------------ page shell */

export function LegalPage({ which }: { which: LegalKey }) {
  const { appName } = useBrand();
  const meta = LEGAL_PAGES.find((p) => p.key === which)!;
  const legal = getConfig().legal ?? {};

  useEffect(() => {
    document.title = `${meta.title} · ${appName}`;
    window.scrollTo(0, 0);
  }, [meta.title, appName]);

  const ctx: Ctx = { appName, legal };
  const software = legal.businessType === 'software';
  const company = legal.companyName?.trim() || appName;
  const updated = legal.lastUpdated?.trim();

  return (
    <main className="bg-white">
      {/* Title band */}
      <section className="border-b border-slate-200/70 bg-slate-50">
        <div className="mx-auto max-w-3xl px-5 py-14 sm:px-6 sm:py-20">
          <p className="text-xs font-semibold uppercase tracking-[0.18em] text-brand-600">Legal</p>
          <h1 className="mt-3 font-display text-3xl font-bold tracking-tight text-slate-900 sm:text-[2.6rem] sm:leading-tight">
            {meta.title}
          </h1>
          <div className="mt-5 flex flex-wrap items-center gap-x-3 gap-y-1 text-sm text-slate-500">
            <span>{company}</span>
            {updated && (
              <>
                <span aria-hidden className="size-1 rounded-full bg-slate-300" />
                <span>Last updated {updated}</span>
              </>
            )}
          </div>
        </div>
      </section>

      {/* Document body */}
      <article className="mx-auto max-w-3xl px-5 pb-20 pt-10 text-[15.5px] leading-[1.8] text-slate-600 sm:px-6 [&_a]:font-medium [&_a]:text-brand-700 [&_a]:underline-offset-2 [&_a:hover]:underline [&_li]:my-2 [&_li]:pl-1 [&_li::marker]:text-slate-400 [&_p]:my-4 [&_strong]:font-semibold [&_strong]:text-slate-800 [&_ul]:my-4 [&_ul]:list-disc [&_ul]:pl-6">
        {which === 'privacy' && (software ? <SoftwarePrivacyPolicy {...ctx} /> : <PrivacyPolicy {...ctx} />)}
        {which === 'terms' && (software ? <SoftwareTerms {...ctx} /> : <TermsAndConditions {...ctx} />)}
        {which === 'refund' && (software ? <SoftwareRefundPolicy {...ctx} /> : <RefundPolicy {...ctx} />)}
      </article>
    </main>
  );
}

/* ------------------------------------------------------------------ helpers */

interface Ctx {
  appName: string;
  legal: LegalConfig;
}

/** Courts clause: the configured city, or neutral wording when none is set (never a visible placeholder). */
function Jurisdiction({ city }: { city?: string }) {
  const c = city?.trim();
  return c ? <>courts at {c}, India</> : <>courts having jurisdiction over the place of our registered office in India</>;
}

function H({ n, children }: { n: number; children: ReactNode }) {
  return (
    <h2 className="mb-1 mt-12 flex items-baseline gap-3 border-t border-slate-100 pt-10 font-display text-[1.3rem] font-bold tracking-tight text-slate-900 first:mt-0 first:border-t-0 first:pt-0">
      <span className="w-7 shrink-0 text-base font-semibold tabular-nums text-brand-600">{String(n).padStart(2, '0')}</span>
      <span>{children}</span>
    </h2>
  );
}

function Company({ legal, appName }: Ctx) {
  const name = legal.companyName?.trim();
  return name ? (
    <>
      <strong>{name}</strong> (&ldquo;{appName}&rdquo;, &ldquo;we&rdquo;, &ldquo;us&rdquo; or &ldquo;our&rdquo;)
    </>
  ) : (
    <>
      <strong>{appName}</strong> (&ldquo;we&rdquo;, &ldquo;us&rdquo; or &ldquo;our&rdquo;)
    </>
  );
}

/** Contact card: only the details that are actually configured are shown. */
function ContactBlock({ legal, appName, grievance }: Ctx & { grievance?: boolean }) {
  const email = (grievance ? legal.grievanceEmail || legal.supportEmail : legal.supportEmail)?.trim();
  const phone = legal.supportPhone?.trim();
  const rows: { label: string; value: ReactNode }[] = [];
  if (grievance && legal.grievanceOfficer?.trim()) rows.push({ label: 'Grievance Officer', value: legal.grievanceOfficer.trim() });
  rows.push({ label: 'Company', value: legal.companyName?.trim() || appName });
  if (legal.address?.trim()) rows.push({ label: 'Registered office', value: legal.address.trim() });
  if (email) rows.push({ label: 'Email', value: <a href={`mailto:${email}`}>{email}</a> });
  if (phone) rows.push({ label: 'Phone', value: <a href={`tel:${phone.replace(/\s+/g, '')}`}>{phone}</a> });

  return (
    <dl className="my-6 divide-y divide-slate-100 overflow-hidden rounded-xl border border-slate-200 bg-white text-[15px] shadow-card">
      {rows.map((r) => (
        <div key={r.label} className="grid gap-1 px-5 py-3.5 sm:grid-cols-[11rem_1fr] sm:gap-4">
          <dt className="text-sm font-medium text-slate-500">{r.label}</dt>
          <dd className="text-slate-800">{r.value}</dd>
        </div>
      ))}
    </dl>
  );
}

function SiteName({ legal, appName }: Ctx) {
  return legal.website ? (
    <a href={legal.website}>{legal.website.replace(/^https?:\/\//, '')}</a>
  ) : (
    <>the {appName} website</>
  );
}

/* ------------------------------------------------------------------ privacy policy */

function PrivacyPolicy(ctx: Ctx) {
  const { appName } = ctx;
  return (
    <>
      <p>
        This Privacy Policy explains how <Company {...ctx} /> collects, uses, stores, shares and protects the personal
        information of retailers, distributors, merchants, their customers and other visitors who use <SiteName {...ctx} />,
        the {appName} mobile application and related services (together, the &ldquo;Platform&rdquo;).
      </p>
      <p>
        By registering on or using the Platform, you agree to this Privacy Policy. It is published in line with the
        Information Technology Act, 2000, the Information Technology (Reasonable Security Practices and Procedures and
        Sensitive Personal Data or Information) Rules, 2011 and the Digital Personal Data Protection Act, 2023.
      </p>

      <H n={1}>Information we collect</H>
      <ul>
        <li>
          <strong>Identity and KYC details:</strong> name, date of birth, mobile number, email address, business name and
          address, PAN, GSTIN, Aadhaar (masked or as permitted by law), photographs and other documents needed for KYC.
        </li>
        <li>
          <strong>Transaction details:</strong> mobile / DTH / consumer numbers, biller details, beneficiary name, bank
          account number and IFSC for money transfers, transaction amounts, dates, reference numbers and status.
        </li>
        <li>
          <strong>Financial details:</strong> wallet balances, top-up and settlement records, and bank details you register
          for settlements. We do not store card numbers, CVV, UPI PIN or net-banking passwords.
        </li>
        <li>
          <strong>Device and usage details:</strong> IP address, device model and identifiers, operating system, browser,
          app version, login history and pages or features used.
        </li>
        <li>
          <strong>Location:</strong> where permitted by you, device location, which is used for fraud prevention and where
          a service provider or regulator requires the location of a transaction.
        </li>
        <li>
          <strong>Biometric data:</strong> for Aadhaar-based services, biometric data is captured by a certified device and
          passed in encrypted form to the authorised bank / UIDAI. We do not store your biometric data.
        </li>
      </ul>

      <H n={2}>How we use your information</H>
      <ul>
        <li>To create and manage your account and complete KYC verification.</li>
        <li>To process recharges, bill payments, money transfers and other transactions you request.</li>
        <li>To maintain your wallet, calculate commissions and charges, and issue invoices and GST documents.</li>
        <li>To send OTPs, transaction alerts, account notices and service updates by SMS, email, WhatsApp or app notification.</li>
        <li>To detect and prevent fraud, misuse, money laundering and security incidents.</li>
        <li>To handle complaints, disputes and refunds.</li>
        <li>To comply with legal, tax and regulatory requirements and with orders of courts and government authorities.</li>
        <li>To improve the Platform, its performance and its features.</li>
      </ul>

      <H n={3}>Sharing of information</H>
      <p>We do not sell or rent your personal information. We share it only as needed to provide the services:</p>
      <ul>
        <li>
          With banks, payment aggregators, BBPS operating units, telecom / DTH operators, billers and other service
          providers that process your transaction.
        </li>
        <li>With KYC, SMS, email, WhatsApp, hosting and cloud service providers that work for us under confidentiality obligations.</li>
        <li>With the distributor or administrator under whom your account is set up, limited to what they need to manage the network.</li>
        <li>
          With regulators, law-enforcement agencies, courts or government authorities when required by law, including the
          RBI, NPCI, UIDAI, tax authorities and the Financial Intelligence Unit.
        </li>
      </ul>

      <H n={4}>Cookies</H>
      <p>
        The Platform uses cookies and browser storage to keep you signed in, remember your preferences and keep your
        session secure. You can block cookies in your browser settings, but some parts of the Platform may then stop working.
      </p>

      <H n={5}>Data security</H>
      <p>
        We use reasonable security practices, including encrypted connections (HTTPS), encryption of sensitive data,
        password and MPIN protection, role-based access, audit logs and regular backups. No system is completely secure,
        so please keep your password, MPIN and OTPs confidential and never share them with anyone, including our staff.
      </p>

      <H n={6}>Data retention</H>
      <p>
        We keep your information for as long as your account is active and afterwards for the period required by law.
        Transaction and KYC records are generally retained for at least five years, or longer if a law, regulator or
        ongoing dispute requires it.
      </p>

      <H n={7}>Your rights</H>
      <p>
        You can view and update your profile details on the Platform. You may also ask us to access, correct or delete your
        personal information, or withdraw consent, by writing to the Grievance Officer below. Some information cannot be
        deleted while your account is active or while the law requires us to keep it. Withdrawing consent may mean we can
        no longer provide some services.
      </p>

      <H n={8}>Children</H>
      <p>The Platform is meant for persons aged 18 years and above. We do not knowingly collect information from children.</p>

      <H n={9}>Third-party links</H>
      <p>
        The Platform may link to websites or services of banks, billers or other third parties. Their privacy practices are
        governed by their own policies, and we are not responsible for them.
      </p>

      <H n={10}>Changes to this policy</H>
      <p>
        We may update this Privacy Policy from time to time. The updated version will be posted on this page with a new
        &ldquo;Last updated&rdquo; date. Continued use of the Platform after a change means you accept the updated policy.
      </p>

      <H n={11}>Grievance Officer</H>
      <p>For any question, request or complaint about your personal information, please contact:</p>
      <ContactBlock {...ctx} grievance />
      <p>We will acknowledge your complaint within 48 hours and try to resolve it within 30 days.</p>
    </>
  );
}

/* ------------------------------------------------------------------ terms and conditions */

function TermsAndConditions(ctx: Ctx) {
  const { appName, legal } = ctx;
  return (
    <>
      <p>
        These Terms & Conditions (&ldquo;Terms&rdquo;) govern your access to and use of <SiteName {...ctx} />, the {appName}{' '}
        mobile application and the services offered through them (together, the &ldquo;Platform&rdquo;), operated by{' '}
        <Company {...ctx} />. By registering on or using the Platform, you agree to these Terms, our{' '}
        <Link to="/privacy-policy">Privacy Policy</Link> and our <Link to="/refund-policy">Refund & Cancellation Policy</Link>.
        If you do not agree, please do not use the Platform.
      </p>

      <H n={1}>Services</H>
      <p>
        The Platform lets registered retailers, distributors and merchants offer services such as mobile and DTH recharges,
        bill payments (including through BBPS), domestic money transfers, Aadhaar-enabled payment services, wallet top-ups
        and related services, as made available from time to time. Many services are provided by banks, operators, billers
        and other partners; we act as a technology platform and intermediary between you and those partners. The services
        available to you may vary by account type and may be added, changed or withdrawn at any time.
      </p>

      <H n={2}>Eligibility and registration</H>
      <ul>
        <li>You must be at least 18 years old and legally able to enter into a contract under Indian law.</li>
        <li>You must give true, complete and current information and complete KYC when asked. We may refuse, suspend or close any account at our discretion.</li>
        <li>One person or business may not hold multiple accounts without our written approval.</li>
      </ul>

      <H n={3}>Account security</H>
      <ul>
        <li>You are responsible for keeping your user ID, password, MPIN and OTPs confidential.</li>
        <li>All transactions made using your login credentials will be treated as made by you.</li>
        <li>Inform us immediately if you suspect any unauthorised use of your account.</li>
      </ul>

      <H n={4}>Wallet, charges and commission</H>
      <ul>
        <li>
          Transactions are paid from your prepaid wallet balance. Funds added to the wallet are to be used for transactions
          on the Platform and do not earn interest.
        </li>
        <li>
          Service charges, commissions and surcharges are shown on the Platform or communicated to you, and may change with
          prior notice. Applicable GST and TDS will be charged or deducted as per law.
        </li>
        <li>
          Wallet top-ups must be made only from bank accounts in your own or your business&apos;s name. We may hold or
          reverse credits that we cannot verify.
        </li>
      </ul>

      <H n={5}>Your responsibilities</H>
      <ul>
        <li>Check the mobile number, consumer number, operator, beneficiary account and IFSC before confirming a transaction. We are not liable for losses caused by incorrect details entered by you.</li>
        <li>Collect only the amounts and charges permitted, and give customers a receipt for every transaction.</li>
        <li>Do not use the Platform for any unlawful, fraudulent or money-laundering activity, or on behalf of persons you have not identified.</li>
        <li>Comply with all applicable laws and with rules of the RBI, NPCI, UIDAI and our partner banks.</li>
        <li>Do not copy, reverse-engineer, overload, or attempt unauthorised access to the Platform or its systems.</li>
      </ul>

      <H n={6}>Transaction processing</H>
      <p>
        A transaction is complete only when it is confirmed successful by the bank, operator or biller. Transactions may be
        delayed, held as pending or fail because of partner or network issues. Failed and pending transactions are handled
        under our <Link to="/refund-policy">Refund & Cancellation Policy</Link>.
      </p>

      <H n={7}>Suspension and termination</H>
      <p>
        We may suspend, limit or close your account, or hold wallet balances, without prior notice if we suspect fraud,
        misuse, breach of these Terms or a legal violation, or if a regulator, bank or law-enforcement agency directs us to.
        On closure, any undisputed wallet balance will be settled to your verified bank account after completing necessary checks.
      </p>

      <H n={8}>Intellectual property</H>
      <p>
        The Platform, its software, design, logos and content are owned by or licensed to us. You may not reproduce,
        modify or distribute them without our written permission. Third-party names and logos belong to their respective owners.
      </p>

      <H n={9}>Limitation of liability</H>
      <p>
        The Platform is provided on an &ldquo;as is&rdquo; and &ldquo;as available&rdquo; basis. We do not guarantee that it
        will be uninterrupted or error-free. To the extent permitted by law, we are not liable for any indirect or
        consequential loss, or for losses caused by banks, operators, billers, networks, events beyond our control, or your
        own errors. Our total liability for any claim will not exceed the service charge we earned on the transaction
        concerned.
      </p>

      <H n={10}>Indemnity</H>
      <p>
        You agree to indemnify us against any loss, claim or penalty arising from your breach of these Terms, your misuse of
        the Platform or your violation of any law.
      </p>

      <H n={11}>Changes to these Terms</H>
      <p>
        We may change these Terms at any time by posting the updated version on this page. Continued use of the Platform
        after a change means you accept the updated Terms.
      </p>

      <H n={12}>Governing law and disputes</H>
      <p>
        These Terms are governed by the laws of India. Any dispute will be subject to the exclusive jurisdiction of the{' '}
        <Jurisdiction city={legal.jurisdictionCity} />.
      </p>

      <H n={13}>Contact us</H>
      <ContactBlock {...ctx} />
    </>
  );
}

/* ------------------------------------------------------------------ refund policy */

function RefundPolicy(ctx: Ctx) {
  const { appName } = ctx;
  return (
    <>
      <p>
        This Refund & Cancellation Policy applies to all transactions made on <SiteName {...ctx} /> and the {appName} mobile
        application (the &ldquo;Platform&rdquo;), operated by <Company {...ctx} />. Please read it together with our{' '}
        <Link to="/terms-and-conditions">Terms & Conditions</Link>.
      </p>

      <H n={1}>Cancellation</H>
      <ul>
        <li>
          Recharges, bill payments and money transfers are processed in real time. Once you confirm a transaction, it
          cannot be cancelled or changed.
        </li>
        <li>Please check the number, operator, biller, amount and beneficiary details carefully before confirming.</li>
      </ul>

      <H n={2}>Successful transactions</H>
      <p>
        No refund is given for a transaction that the bank, operator or biller has confirmed as successful. This includes a
        recharge or payment made to a wrong number, wrong operator, wrong consumer number or wrong bank account because of
        details entered by you. In such cases we will, on request, help you contact the operator, biller or bank, but any
        recovery is at their discretion.
      </p>

      <H n={3}>Failed transactions</H>
      <p>
        If a transaction fails, the full amount (including any charge) is automatically credited back to your {appName}{' '}
        wallet. This normally happens instantly and in any case within <strong>24 hours</strong>.
      </p>

      <H n={4}>Pending transactions</H>
      <p>
        Sometimes a transaction stays pending while we wait for a final status from the bank, operator or biller. We
        resolve pending transactions as soon as the final status arrives:
      </p>
      <ul>
        <li>If it turns successful, no refund is made.</li>
        <li>If it turns failed, the amount is credited back to your wallet.</li>
      </ul>
      <p>
        Most pending transactions are resolved within <strong>72 hours</strong>. Money transfers and Aadhaar-based
        transactions follow the turnaround times set by the RBI and NPCI, which can take up to <strong>5 working days</strong>{' '}
        for bank-side reversals.
      </p>

      <H n={5}>Money debited but service not received</H>
      <p>
        If a transaction shows successful but the customer did not receive the recharge, bill credit or money, raise a
        complaint from the Complaints section of the Platform or contact support within <strong>7 days</strong> of the
        transaction, with the transaction ID. We will check with the bank, operator or biller and, if the service was not
        delivered, credit the amount back to your wallet once they confirm it.
      </p>

      <H n={6}>Wallet top-ups and balance</H>
      <ul>
        <li>
          If money is debited from your bank account but not credited to your wallet, share the bank reference / UTR with
          support. After verification the amount is credited to your wallet, or returned to the source bank account, within{' '}
          <strong>3 working days</strong>.
        </li>
        <li>
          Wallet balance cannot be withdrawn as cash. On request, or when your account is closed, any undisputed balance is
          refunded to your verified bank account within <strong>7 working days</strong> after the necessary checks.
        </li>
        <li>Amounts held for suspected fraud or on the direction of a bank, regulator or law-enforcement agency will be released only after the matter is cleared.</li>
      </ul>

      <H n={7}>Service and subscription fees</H>
      <p>
        Registration, ID activation, subscription and other service fees are non-refundable once the service has been
        activated, unless stated otherwise at the time of purchase or required by law.
      </p>

      <H n={8}>Mode of refund</H>
      <p>
        Refunds for transactions are credited to your {appName} wallet. Refunds of wallet balance are made only to a bank
        account in your own or your business&apos;s name. We do not refund in cash.
      </p>

      <H n={9}>Contact for refunds</H>
      <p>For any refund, cancellation or transaction dispute, please contact us with your registered mobile number and transaction ID:</p>
      <ContactBlock {...ctx} />
      <p>
        If you are not satisfied with our resolution, you may escalate it to our Grievance Officer listed in the{' '}
        <Link to="/privacy-policy">Privacy Policy</Link>.
      </p>
    </>
  );
}

/* ================================================================== software-company variant
 * Used when config.json → legal.businessType is "software": a company that sells software
 * products (GST, accounting, CRM, helpdesk), subscriptions, hosting and custom development.
 */

function SoftwarePrivacyPolicy(ctx: Ctx) {
  const { appName } = ctx;
  return (
    <>
      <p>
        This Privacy Policy explains how <Company {...ctx} /> collects, uses, stores, shares and protects personal
        information when you visit <SiteName {...ctx} />, use our software products, mobile applications and online
        services, or engage us for development, hosting or support (together, the &ldquo;Services&rdquo;).
      </p>
      <p>
        By using the Services, you agree to this Privacy Policy. It is published in line with the Information Technology
        Act, 2000, the Information Technology (Reasonable Security Practices and Procedures and Sensitive Personal Data or
        Information) Rules, 2011 and the Digital Personal Data Protection Act, 2023.
      </p>

      <H n={1}>Information we collect</H>
      <ul>
        <li>
          <strong>Contact and account details:</strong> name, business name, email address, mobile number, address,
          GSTIN, PAN and login credentials (passwords are stored only in encrypted / hashed form).
        </li>
        <li>
          <strong>Billing details:</strong> invoices, payment records and transaction references. Card, UPI and net-banking
          details are handled by our payment gateway; we do not store card numbers, CVV or UPI PINs.
        </li>
        <li>
          <strong>Your business data:</strong> records you or your users enter into our software, such as invoices,
          ledgers, customers, leads and support tickets (&ldquo;Customer Data&rdquo;).
        </li>
        <li>
          <strong>Project information:</strong> requirements, documents, files and access details you share with us for
          custom development, integration, hosting or support work.
        </li>
        <li>
          <strong>Technical and usage details:</strong> IP address, browser, device and app version, log-in history,
          error logs and pages or features used.
        </li>
        <li>
          <strong>Communications:</strong> enquiries, emails, calls, WhatsApp messages and support requests you send us.
        </li>
      </ul>

      <H n={2}>How we use your information</H>
      <ul>
        <li>To provide, set up, host, maintain and support the Services you have purchased or requested.</li>
        <li>To create and manage your account, process payments and issue GST invoices.</li>
        <li>To respond to enquiries, give quotations and deliver custom development projects.</li>
        <li>To send service notices, renewal reminders, security alerts and, with your consent, product updates.</li>
        <li>To keep the Services secure, prevent misuse and fix errors.</li>
        <li>To improve our products and develop new features.</li>
        <li>To comply with legal, tax and regulatory requirements.</li>
      </ul>

      <H n={3}>Your business data</H>
      <p>
        Customer Data belongs to you. We process it only to provide the Services, on your instructions, and do not sell it
        or use it for advertising. Our staff access it only when needed for setup, support, troubleshooting or as required
        by law. You are responsible for having the right to store the personal data of your own customers in our software.
      </p>

      <H n={4}>Sharing of information</H>
      <p>We do not sell or rent your personal information. We share it only with:</p>
      <ul>
        <li>Hosting, cloud, email, SMS, WhatsApp and payment-gateway providers that help us run the Services, under confidentiality obligations.</li>
        <li>Government portals you ask the software to connect to, such as the GST, e-invoice (IRP) and e-way bill systems.</li>
        <li>Third-party services you choose to integrate with our software.</li>
        <li>Courts, regulators or government authorities when required by law.</li>
      </ul>

      <H n={5}>Cookies</H>
      <p>
        Our website and software use cookies and browser storage to keep you signed in, remember your preferences and keep
        sessions secure. You can block cookies in your browser, but some features may then stop working.
      </p>

      <H n={6}>Data security</H>
      <p>
        We use reasonable security practices, including HTTPS encryption, encrypted storage of sensitive data, role-based
        access, audit logs and regular backups. No system is completely secure, so please keep your passwords confidential
        and inform us immediately of any suspected unauthorised access.
      </p>

      <H n={7}>Data retention</H>
      <p>
        We keep your information while your account or project is active. After a subscription ends, you may export your
        Customer Data within 30 days; after that it may be deleted from active systems. Billing and tax records are kept
        for the period required by law, generally at least eight years.
      </p>

      <H n={8}>Your rights</H>
      <p>
        You may ask us to access, correct, export or delete your personal information, or withdraw consent for marketing
        messages, by writing to the Grievance Officer below. Some information must be kept for legal or tax reasons.
      </p>

      <H n={9}>Children</H>
      <p>The Services are meant for businesses and persons aged 18 years and above. We do not knowingly collect information from children.</p>

      <H n={10}>Changes to this policy</H>
      <p>
        We may update this Privacy Policy from time to time. The updated version will be posted on this page with a new
        &ldquo;Last updated&rdquo; date. Continued use of the Services means you accept the updated policy.
      </p>

      <H n={11}>Grievance Officer</H>
      <p>For any question, request or complaint about your personal information at {appName}, please contact:</p>
      <ContactBlock {...ctx} grievance />
      <p>We will acknowledge your complaint within 48 hours and try to resolve it within 30 days.</p>
    </>
  );
}

function SoftwareTerms(ctx: Ctx) {
  const { appName, legal } = ctx;
  return (
    <>
      <p>
        These Terms & Conditions (&ldquo;Terms&rdquo;) govern your use of <SiteName {...ctx} /> and of the software
        products, applications, hosting, development and support services (together, the &ldquo;Services&rdquo;) provided
        by <Company {...ctx} />. By using the Services, placing an order or accepting a quotation, you agree to these Terms,
        our <Link to="/privacy-policy">Privacy Policy</Link> and our <Link to="/refund-policy">Refund & Cancellation Policy</Link>.
      </p>

      <H n={1}>Our services</H>
      <ul>
        <li><strong>Software products:</strong> GST and e-invoicing, accounting, CRM, helpdesk and other products, offered on subscription or licence.</li>
        <li><strong>Custom development:</strong> websites, web applications, Android apps and API integrations built to your requirements.</li>
        <li><strong>Hosting and support:</strong> server hosting, maintenance, annual maintenance contracts (AMC) and technical support.</li>
      </ul>
      <p>The exact scope, price and timelines of each order are as stated in the plan, quotation, proposal or invoice for it.</p>

      <H n={2}>Accounts</H>
      <ul>
        <li>You must give accurate information and keep your login details confidential.</li>
        <li>You are responsible for all activity under your account and for the users you add to it.</li>
        <li>Inform us immediately of any unauthorised use of your account.</li>
      </ul>

      <H n={3}>Subscriptions and licences</H>
      <ul>
        <li>We grant you a limited, non-exclusive, non-transferable right to use our software products for your own business during the paid subscription or licence period.</li>
        <li>Subscriptions renew for the same period unless cancelled before the renewal date. Prices may change at renewal with prior notice.</li>
        <li>If payment is not received, access may be suspended after the due date and restored once the dues are cleared.</li>
      </ul>

      <H n={4}>Payments and taxes</H>
      <ul>
        <li>Prices are in Indian Rupees and exclusive of GST unless stated otherwise. GST and other applicable taxes are charged as per law.</li>
        <li>For custom development, payments are due as per the milestones in the quotation. Work may be paused if a payment is overdue.</li>
        <li>Refunds, where applicable, are governed by our <Link to="/refund-policy">Refund & Cancellation Policy</Link>.</li>
      </ul>

      <H n={5}>Custom development</H>
      <ul>
        <li>You will provide requirements, content, approvals and access on time. Delays on your side may extend the delivery timeline.</li>
        <li>Changes beyond the agreed scope will be quoted and charged separately.</li>
        <li>Delivered work is deemed accepted if no defects are reported within 7 days of delivery.</li>
        <li>
          On full payment, you own the deliverables made specifically for you, as stated in the quotation. We keep ownership
          of our own pre-existing code, libraries, frameworks and tools, and grant you a licence to use them as part of the
          deliverables.
        </li>
      </ul>

      <H n={6}>Hosting, uptime and support</H>
      <p>
        We aim to keep hosted Services available at all times, but do not guarantee uninterrupted service. Planned
        maintenance will be notified where possible. Support is provided through the channels and hours stated in your plan
        or AMC. Third-party services such as government portals, payment gateways, SMS or WhatsApp providers may be
        unavailable for reasons outside our control.
      </p>

      <H n={7}>Your data and acceptable use</H>
      <ul>
        <li>You own the data you enter into the Services and are responsible for its accuracy and legality, including GST returns and invoices filed using the software.</li>
        <li>You will not use the Services for any unlawful purpose, to send spam, to store malicious code, or to attempt unauthorised access.</li>
        <li>You will not copy, resell, sublicense, reverse-engineer or modify our software except as allowed in writing.</li>
      </ul>

      <H n={8}>Intellectual property</H>
      <p>
        The {appName} name, logos, website, software products and documentation are owned by or licensed to us. Nothing in
        these Terms transfers them to you, except the deliverables described in section 5. Third-party names and logos
        belong to their respective owners.
      </p>

      <H n={9}>Confidentiality</H>
      <p>
        Each party will keep the other&apos;s confidential business information private and use it only for the purpose of
        the Services, except where disclosure is required by law.
      </p>

      <H n={10}>Limitation of liability</H>
      <p>
        The Services are provided on an &ldquo;as is&rdquo; and &ldquo;as available&rdquo; basis. To the extent permitted by
        law, we are not liable for indirect or consequential losses, loss of profit or data, or penalties arising from
        incorrect data entered by you or failures of third-party systems. Our total liability for any claim is limited to
        the amount you paid us for the Service concerned in the 12 months before the claim.
      </p>

      <H n={11}>Suspension and termination</H>
      <p>
        You may cancel a subscription at any time, effective at the end of the current billing period. We may suspend or
        terminate the Services for non-payment, breach of these Terms or misuse. After termination you may export your data
        within 30 days, as described in our <Link to="/privacy-policy">Privacy Policy</Link>.
      </p>

      <H n={12}>Changes to these Terms</H>
      <p>
        We may update these Terms by posting the new version on this page. Continued use of the Services after a change
        means you accept the updated Terms.
      </p>

      <H n={13}>Governing law and disputes</H>
      <p>
        These Terms are governed by the laws of India. Any dispute will be subject to the exclusive jurisdiction of the{' '}
        <Jurisdiction city={legal.jurisdictionCity} />.
      </p>

      <H n={14}>Contact us</H>
      <ContactBlock {...ctx} />
    </>
  );
}

function SoftwareRefundPolicy(ctx: Ctx) {
  return (
    <>
      <p>
        This Refund & Cancellation Policy applies to software products, subscriptions, custom development, hosting and
        support services purchased from <Company {...ctx} />. Please read it together with our{' '}
        <Link to="/terms-and-conditions">Terms & Conditions</Link>.
      </p>

      <H n={1}>Free demo and trial</H>
      <p>
        We encourage you to take a free demo or trial before buying, where available, so that you can check that the
        product meets your needs.
      </p>

      <H n={2}>Software subscriptions and licences</H>
      <ul>
        <li>
          <strong>New purchase:</strong> if you are not satisfied, you may request a refund within <strong>7 days</strong>{' '}
          of your first payment for a product. The refund will be the amount paid, less any one-time setup, data migration
          or customisation charges and payment-gateway fees.
        </li>
        <li>
          <strong>Renewals:</strong> renewal payments are not refundable. You can cancel before the renewal date to stop
          the next charge.
        </li>
        <li>
          <strong>Cancellation:</strong> you can cancel a subscription at any time. It stays active until the end of the
          paid period; no refund is given for the unused part of that period.
        </li>
        <li>Plan upgrades are adjusted on a pro-rata basis. Downgrades take effect from the next billing period.</li>
      </ul>

      <H n={3}>Custom development projects</H>
      <ul>
        <li>
          If you cancel before work has started, the advance paid is refunded after deducting the cost of any analysis,
          design or planning already done.
        </li>
        <li>Once work has started, the advance is not refundable. Payments for milestones already delivered are not refundable.</li>
        <li>
          If we are unable to deliver an agreed milestone, the amount paid for that undelivered milestone will be refunded.
        </li>
      </ul>

      <H n={4}>Non-refundable items</H>
      <ul>
        <li>Domain registration, SSL certificates, third-party licences and other items purchased from third parties on your behalf.</li>
        <li>Hosting, AMC and support charges for a period that has already started.</li>
        <li>Setup, installation, training, data migration and customisation charges once the work is done.</li>
      </ul>

      <H n={5}>Duplicate or excess payment</H>
      <p>
        If you are charged twice or pay more than the invoice amount, the extra amount will be refunded in full after
        verification.
      </p>

      <H n={6}>How to request a refund</H>
      <p>
        Email us from your registered email address with your invoice number, payment reference and reason for the
        request. We will reply within <strong>3 working days</strong>.
      </p>

      <H n={7}>Refund timeline</H>
      <p>
        Approved refunds are processed within <strong>7 working days</strong> to the original payment method or to your
        bank account. Your bank or payment provider may take a few more days to credit it. Any GST charged will be adjusted
        through a credit note as per law.
      </p>

      <H n={8}>Contact us</H>
      <ContactBlock {...ctx} />
    </>
  );
}
