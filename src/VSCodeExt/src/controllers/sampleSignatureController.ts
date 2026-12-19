import { Range, window } from 'vscode';
import { RequestMetadata } from '../models/requestMetadata';
import { RequestStatusEntry } from '../utils/requestStatusBarEntry';
import { Selector } from '../utils/selector';
import { getCurrentTextDocument } from '../utils/workspaceUtility';
import { HttpRequestParser } from '../utils/httpRequestParser';
import type { PerformanceBehavior } from '../utils/httpRequestParser';
import { RequestVariableCache } from '../utils/requestVariableCache';
import { HttpResponseTextDocumentView } from '../views/httpResponseTextDocumentView';
import * as os from 'os';
import type { HttpRequestParameters } from '../chttp-win32-x64/CHttpExtension';

type CHttpExtensionModule = typeof import('../chttp-win32-x64/CHttpExtension');

export class SampleSignatureController {
    private readonly requestStatusEntry: RequestStatusEntry;
    private readonly textDocumentView: HttpResponseTextDocumentView;

    public constructor() {
        this.requestStatusEntry = new RequestStatusEntry();
        this.textDocumentView = new HttpResponseTextDocumentView();
    }

    public async run(range: Range) {
        this.requestStatusEntry.updateStatus("Working...");

        const editor = window.activeTextEditor;
        const document = getCurrentTextDocument();
        if (!editor || !document) {
            return;
        }

        const selectedRequest = await Selector.getRequest(editor, range);
        if (!selectedRequest) {
            return;
        }

        const { metadatas: metadata } = selectedRequest;
        if (metadata.has(RequestMetadata.Note)) {
            const userConfirmed = await window.showWarningMessage('Are you sure you want to send this request?', 'Yes', 'No');
            if (userConfirmed !== 'Yes') {
                return;
            }
        }

        try {
            const parser = new HttpRequestParser(selectedRequest.text);
            const httpRequest = await parser.parseHttpRequest(metadata.get(RequestMetadata.Name));
            const chttpModule = require(`../chttp-${os.platform()}-${os.arch()}/CHttpExtension.node`);
            const requestParameters = this.createRequestParameters(chttpModule, httpRequest);
            const signingCertificate = new chttpModule.CertificatePaths();
            signingCertificate.clientCertificatePath = metadata.get(RequestMetadata.SignatureGenCertificate);
            signingCertificate.clientCertificateKeyPath = metadata.get(RequestMetadata.SignatureGenCertificateKey);
            const response = await chttpModule.CHttpExt.signRequestAsync(
                requestParameters,
                signingCertificate,
                metadata.get(RequestMetadata.SignatureGenContentDigestHash));

            if (metadata.has(RequestMetadata.Name)) {
                RequestVariableCache.add(document, metadata.get(RequestMetadata.Name)!, response);
            }
            this.textDocumentView.render(response);
            this.requestStatusEntry.updateStatus("Completed");
        } catch (reason: any) {
            this.requestStatusEntry.updateStatus("Error");
            if ("message" in reason) {
                window.showErrorMessage(reason.message);
            } else {
                window.showErrorMessage("Command failed");
            }
        }
    }

    private createRequestParameters(
        chttpModule: CHttpExtensionModule,
        httpRequest: PerformanceBehavior): HttpRequestParameters {
        const requestParameters = new chttpModule.HttpRequestParameters();
        requestParameters.method = httpRequest.method;
        requestParameters.uri = httpRequest.uri;
        requestParameters.version = httpRequest.version;
        requestParameters.headers = httpRequest.headers;
        requestParameters.body = httpRequest.content;
        return requestParameters;
    }
}
