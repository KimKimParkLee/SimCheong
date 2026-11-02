#import <AVFoundation/AVFoundation.h>

typedef void (*TTSFinishedCallback)(const char* text);

static AVSpeechSynthesizer *synthesizer = nil;
static TTSFinishedCallback finishedCallback = NULL;

static void NotifyFinished(AVSpeechUtterance *utterance) {
    if (finishedCallback != NULL) {
        finishedCallback([utterance.speechString UTF8String]);
    }
}

// 안내 한 건이 끝나거나 끊기면 C# 쪽(TTSBridge.OnSpeechFinished)에 알린다
@interface TTSBridgeDelegate : NSObject <AVSpeechSynthesizerDelegate>
@end

@implementation TTSBridgeDelegate
- (void)speechSynthesizer:(AVSpeechSynthesizer *)s didFinishSpeechUtterance:(AVSpeechUtterance *)utterance {
    NotifyFinished(utterance);
}
- (void)speechSynthesizer:(AVSpeechSynthesizer *)s didCancelSpeechUtterance:(AVSpeechUtterance *)utterance {
    NotifyFinished(utterance);
}
@end

// synthesizer.delegate는 약한 참조라서 따로 붙잡아둔다
static TTSBridgeDelegate *synthesizerDelegate = nil;

static AVSpeechSynthesizer *GetSynthesizer() {
    if (synthesizer == nil) {
        synthesizer = [[AVSpeechSynthesizer alloc] init];
        synthesizerDelegate = [[TTSBridgeDelegate alloc] init];
        synthesizer.delegate = synthesizerDelegate;
    }
    return synthesizer;
}

extern "C" {
    // interrupt=true: 말하고 있거나 대기 중인 발화를 즉시 정리하고 바로 말한다 (위험 경고)
    // interrupt=false: 앞의 발화가 끝난 뒤 이어서 말한다 (AVSpeechSynthesizer가 알아서 대기열에 쌓음)
    void _TTS_SpeakWithMode(const char* text, bool interrupt) {
        AVSpeechSynthesizer *s = GetSynthesizer();
        if (interrupt && s.isSpeaking) {
            [s stopSpeakingAtBoundary:AVSpeechBoundaryImmediate];
        }

        NSString *str = [NSString stringWithUTF8String:text];
        AVSpeechUtterance *utterance = [AVSpeechUtterance speechUtteranceWithString:str];
        utterance.voice = [AVSpeechSynthesisVoice voiceWithLanguage:@"ko-KR"];
        utterance.rate = 0.52f;
        // VoiceOver를 쓰는 사용자는 자신이 정한 말하기 속도를 따르게 한다
        if (@available(iOS 14.0, *)) {
            utterance.prefersAssistiveTechnologySettings = YES;
        }
        [s speakUtterance:utterance];
    }

    // 이전 호출부 호환용
    void _TTS_Speak(const char* text) {
        _TTS_SpeakWithMode(text, true);
    }

    void _TTS_Stop() {
        [GetSynthesizer() stopSpeakingAtBoundary:AVSpeechBoundaryImmediate];
    }

    bool _TTS_IsSpeaking() {
        return GetSynthesizer().isSpeaking;
    }

    void _TTS_SetFinishedCallback(TTSFinishedCallback callback) {
        finishedCallback = callback;
    }
}
