// Content for the public website as a software / IT services company.
// Every product listed here is something this codebase actually ships - no invented clients
// or figures. Run: node pages.mjs  -> writes Apply-ITServices-Website.sql next to this file.
import { writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const img = (id) => `https://images.unsplash.com/photo-${id}?auto=format&fit=crop&w=1200&q=80`;

const ADDRESS = 'Shop No. 2, Plot No. 58/3, Guru Vatika, Old Thana Naka Road, Panvel, Raigad, Maharashtra - 410206';
const PHONE = '+91 96996 23623';
const EMAIL = 'sams.strategypvtltd@gmail.com';

const techBand = {
  type: 'stats',
  items: [
    { value: '.NET 9', label: 'C# / ASP.NET Core APIs' },
    { value: 'React', label: 'TypeScript web apps' },
    { value: 'Kotlin', label: 'Native Android apps' },
    { value: 'SQL Server', label: 'Enterprise databases' },
  ],
};

const pages = {
  home: {
    meta: 'Software company - GST & e-invoicing, accounting, CRM, helpdesk and other business software products, plus custom web and Android development.',
    sections: [
      {
        type: 'hero',
        slides: [
          {
            heading: 'Software that runs real businesses',
            sub: 'We design, build and maintain web platforms, Android apps and back-office systems - from the first requirement to production hosting and support.',
            image: img('1498050108023-c5249f4df085'),
            ctaText: 'Our Services',
            ctaLink: '/services',
          },
          {
            heading: 'Ready-made software products',
            sub: 'GST billing, accounting, CRM, helpdesk, customer onboarding and website management - licensed, installed on your own domain and supported by us.',
            image: img('1551288049-bebda4e38f71'),
            ctaText: 'See what we build',
            ctaLink: '/services',
          },
          {
            heading: 'GST, accounting and compliance software',
            sub: 'Tax invoices, e-invoicing, GSTR-1 export, GSTR-2B reconciliation, TDS and bank reconciliation - automated inside your own system.',
            image: img('1460925895917-afdab827c52f'),
            ctaText: 'Talk to us',
            ctaLink: '/contact',
          },
        ],
      },
      {
        type: 'features',
        heading: 'What we do',
        items: [
          { icon: 'Globe', title: 'Web Application Development', text: 'Secure, role-based business portals and dashboards built with ASP.NET Core and React.' },
          { icon: 'Smartphone', title: 'Android App Development', text: 'Native Kotlin apps with push notifications, signed releases and a shared API with your web portal.' },
          { icon: 'Star', title: 'Software Products', text: 'Ready business software - GST, accounting, CRM, helpdesk and more - licensed under your own brand.' },
          { icon: 'TrendingUp', title: 'GST & Accounting Software', text: 'Invoices, e-invoice IRN, GST returns data, ITC reconciliation and financial reports.' },
          { icon: 'Zap', title: 'API Integration', text: 'SMS, e-mail, push notification, e-invoice and other third-party API integrations with full request/response logging.' },
          { icon: 'Shield', title: 'Hosting, Security & Support', text: 'IIS / Windows Server deployment, encrypted APIs, backups, monitoring and ongoing maintenance.' },
        ],
      },
      techBand,
      {
        type: 'textImage',
        heading: 'Our software products',
        side: 'right',
        image: img('1551288049-bebda4e38f71'),
        html:
          '<p>We sell ready-to-deploy software products that we install on your own domain and server, under your brand, and support after launch.</p>' +
          '<ul>' +
          '<li><strong>GST &amp; E-Invoicing Software</strong> - tax invoices, IRN, GSTR-1 export, 2B reconciliation, TDS</li>' +
          '<li><strong>Accounting &amp; Bank Reconciliation</strong> - ledgers, day book, statement import, P&amp;L</li>' +
          '<li><strong>CRM &amp; Lead Management</strong> - leads, enquiries, call-backs and sales targets</li>' +
          '<li><strong>Helpdesk &amp; Ticketing</strong> - support tickets with status and history</li>' +
          '<li><strong>KYC &amp; Customer Onboarding</strong> - documents, eKYC and approval workflows</li>' +
          '<li><strong>Website Builder / CMS</strong> - pages, sliders and media you edit yourself</li>' +
          '</ul>' +
          '<p>Every product runs on the web and Android, with role-based access and audit logs.</p>',
      },
      {
        type: 'features',
        heading: 'How we work',
        items: [
          { icon: 'Users', title: '1 · Understand', text: 'We study your process and agree the scope, timeline and cost in writing before any code is written.' },
          { icon: 'Clock', title: '2 · Build & review', text: 'Work is delivered in short milestones you can test on a staging setup, with changes tracked in version control.' },
          { icon: 'HeartHandshake', title: '3 · Launch & support', text: 'We deploy to your server or domain, train your team and stay on for maintenance and enhancements.' },
        ],
      },
      {
        type: 'cta',
        heading: 'Have a project in mind?',
        text: 'Tell us what you need - a new product, an integration or help with an existing system - and we will come back with a clear proposal.',
        buttonText: 'Contact Us',
        buttonLink: '/contact',
      },
    ],
  },

  services: {
    meta: 'Software products for GST, accounting, CRM and helpdesk, plus custom software, Android apps, API integration, hosting and support.',
    sections: [
      {
        type: 'hero',
        slides: [
          {
            heading: 'Our Services',
            sub: 'End-to-end software development - design, build, integration, deployment and support under one team.',
            image: img('1517694712202-14dd9538aa97'),
            ctaText: 'Discuss your project',
            ctaLink: '/contact',
          },
        ],
      },
      {
        type: 'features',
        heading: 'Development',
        items: [
          { icon: 'Globe', title: 'Custom Web Applications', text: 'Admin panels, partner portals, dashboards and internal tools with role-based access and audit trails.' },
          { icon: 'Smartphone', title: 'Android Apps', text: 'Native Kotlin apps, Play Store / APK releases, Firebase push notifications and offline-friendly screens.' },
          { icon: 'Star', title: 'Software Products', text: 'Licensed, ready-to-deploy products for GST, accounting, CRM, helpdesk, onboarding and website management.' },
        ],
      },
      {
        type: 'features',
        heading: 'Business & Compliance Software',
        items: [
          { icon: 'TrendingUp', title: 'GST & E-Invoicing', text: 'Tax invoices, credit notes, IRN generation, GSTR-1 JSON export, GSTR-2B import and ITC reconciliation.' },
          { icon: 'Wallet', title: 'Accounting & Reconciliation', text: 'Double-entry ledgers, TDS, bank statement import and reconciliation, P&L and outstanding reports.' },
          { icon: 'Star', title: 'Reports & Analytics', text: 'Live dashboards, scheduled daily snapshots and complete exports to Excel/CSV.' },
        ],
      },
      {
        type: 'features',
        heading: 'Integration & Operations',
        items: [
          { icon: 'Zap', title: 'API Integration', text: 'Third-party SMS, e-mail, push notification, e-invoice and government gateway APIs - with retries and logs.' },
          { icon: 'Shield', title: 'Deployment & Security', text: 'Windows Server / IIS hosting, SSL, encrypted APIs, JWT sessions, backups and access policies.' },
          { icon: 'HeartHandshake', title: 'Maintenance & AMC', text: 'Bug fixes, upgrades, monitoring and new features on an annual maintenance or per-request basis.' },
        ],
      },
      techBand,
      {
        type: 'textImage',
        heading: 'Engagement models',
        side: 'left',
        image: img('1522071820081-009f0129c71c'),
        html:
          '<h3>Fixed-scope project</h3><p>A written scope, timeline and price agreed up front, paid in milestones.</p>' +
          '<h3>White-label licence + setup</h3><p>Our ready software products installed on your domain and server under your brand, with a one-time setup fee.</p>' +
          '<h3>Annual maintenance (AMC)</h3><p>Ongoing support, hosting help and enhancements for an agreed yearly fee.</p>' +
          '<p>Every engagement is quoted in writing and invoiced with GST.</p>',
      },
      {
        type: 'cta',
        heading: 'Need a quotation?',
        text: 'Share your requirement and we will send a written proposal with scope, timeline and pricing.',
        buttonText: 'Request a Quote',
        buttonLink: '/contact',
      },
    ],
  },

  about: {
    meta: 'A software company selling GST, accounting, CRM and helpdesk products and building custom web and Android software for Indian businesses.',
    sections: [
      {
        type: 'hero',
        slides: [
          {
            heading: 'About Us',
            sub: 'A software development company building dependable business systems for Indian companies.',
            image: img('1522071820081-009f0129c71c'),
          },
        ],
      },
      {
        type: 'textImage',
        heading: 'Who we are',
        side: 'right',
        image: img('1555066931-4365d14bab8c'),
        html:
          '<p>We are a software development team based in Panvel, Maharashtra. We build and maintain web platforms, Android apps and back-office systems for businesses that need software they can rely on every day.</p>' +
          '<p>We sell multiple software products - GST and e-invoicing, accounting and bank reconciliation, CRM, helpdesk, customer onboarding and website management - and we build custom software when a business needs something of its own.</p>' +
          '<p>We handle the whole lifecycle - requirements, development, testing, deployment on your server and long-term support.</p>',
      },
      {
        type: 'features',
        heading: 'Domains we work in',
        items: [
          { icon: 'TrendingUp', title: 'Tax & Compliance', text: 'GST invoicing, e-invoicing, GSTR-1 / 2B data, ITC reconciliation and TDS for Indian businesses.' },
          { icon: 'Wallet', title: 'Accounting & Finance', text: 'Double-entry ledgers, day book, bank statement reconciliation, outstanding and profit reporting.' },
          { icon: 'Banknote', title: 'Invoicing & Subscription Billing', text: 'Invoice templates and numbering series, credit notes, subscription plans and usage-based charges.' },
          { icon: 'Users', title: 'B2B Distribution Networks', text: 'Multi-level user hierarchies with roles, permissions, targets and per-user reporting.' },
          { icon: 'Shield', title: 'KYC & Identity Verification', text: 'Digital onboarding, eKYC, document upload and approval workflows with full audit trail.' },
          { icon: 'Star', title: 'CRM & Lead Management', text: 'Lead capture, enquiries, call-back requests and sales targets tracked in one place.' },
          { icon: 'HeartHandshake', title: 'Helpdesk & Ticketing', text: 'Support tickets and complaints with categories, status tracking and resolution history.' },
          { icon: 'Phone', title: 'Messaging & Notifications', text: 'SMS, e-mail, bulk messaging, in-app alerts, Firebase push notifications and webhooks.' },
          { icon: 'Globe', title: 'CMS & Website Management', text: 'Website builders, sliders, news and media libraries that business owners edit themselves.' },
        ],
      },
      techBand,
      {
        type: 'features',
        heading: 'What we stand for',
        items: [
          { icon: 'Shield', title: 'Security by default', text: 'Encrypted APIs, deny-by-default access policies and full audit logs.' },
          { icon: 'Clock', title: 'Clear delivery', text: 'Written scope, milestone releases and honest timelines.' },
          { icon: 'HeartHandshake', title: 'Long-term support', text: 'We stay with the software after launch - fixes, upgrades and new features.' },
        ],
      },
      {
        type: 'cta',
        heading: 'Let us build something together',
        text: 'Whether it is a new product or improving an existing system, we would like to hear about it.',
        buttonText: 'Contact Us',
        buttonLink: '/contact',
      },
    ],
  },

  contact: {
    meta: 'Contact us for software products, custom development, GST software, Android apps and support.',
    sections: [
      {
        type: 'hero',
        slides: [
          {
            heading: 'Contact Us',
            sub: 'Talk to us about a new project, a quotation or support for your existing software.',
            image: img('1497366216548-37526070297c'),
          },
        ],
      },
      { type: 'contact', address: ADDRESS, phone: PHONE, email: EMAIL, mapEmbed: 'https://www.google.com/maps?q=Old+Thana+Naka+Road+Panvel+410206&output=embed' },
      {
        type: 'textImage',
        heading: 'How to reach us',
        side: 'right',
        image: img('1556761175-5973dc0f32e7'),
        html:
          '<p><strong>Business hours:</strong> Monday to Saturday, 10:00 AM - 7:00 PM IST.</p>' +
          '<p><strong>New projects &amp; quotations:</strong> e-mail your requirement and we reply within one business day.</p>' +
          `<p><strong>Support for existing clients:</strong> call ${PHONE} or e-mail ${EMAIL} with your installation name and a short description of the issue.</p>`,
      },
      {
        type: 'cta',
        heading: 'Existing client?',
        text: 'Sign in to your portal to manage your account.',
        buttonText: 'Client Login',
        buttonLink: '/login',
      },
    ],
  },
};

const here = dirname(fileURLToPath(import.meta.url));
const sq = (s) => "N'" + s.replace(/'/g, "''") + "'";

let sql = `-- Public website: IT services content. Generated by pages.mjs - edit that, not this.
-- Keeps a copy of the current pages in WebsitePageBackup_20261118 before overwriting.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRAN;
IF OBJECT_ID('dbo.WebsitePageBackup_20261118') IS NULL
    SELECT * INTO dbo.WebsitePageBackup_20261118 FROM dbo.WebsitePageMasters;
`;
for (const [slug, p] of Object.entries(pages)) {
  const json = JSON.stringify(p.sections);
  JSON.parse(json);
  sql += `UPDATE dbo.WebsitePageMasters SET SectionsJson = ${sq(json)}, MetaDescription = ${sq(p.meta)} WHERE Slug = '${slug}';
IF @@ROWCOUNT <> 1 THROW 50001, 'Page "${slug}" not found', 1;
`;
}
sql += `COMMIT;
PRINT 'Website pages updated. Backup: dbo.WebsitePageBackup_20261118';
`;
writeFileSync(join(here, 'Apply-ITServices-Website.sql'), '﻿' + sql, 'utf8');
console.log('wrote Apply-ITServices-Website.sql');
